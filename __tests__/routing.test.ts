import { describe, it, expect, beforeEach, beforeAll, afterEach, jest } from '@jest/globals';
import { APIGatewayProxyEvent } from 'aws-lambda';
import { context, trace } from '@opentelemetry/api';
import { NotFoundError, ValidationError } from '@errors';
import { logger, loggerProvider } from '@utils';
import { MockFn, mockController } from '../test/mocks';

jest.unstable_mockModule('@config/container', () => ({
    catController: mockController(),
    dogController: mockController(),
}));

const mockId = '91ed1c70-5412-449a-b949-80542a4eb3d5';
let controllers: Record<string, Record<string, jest.Mock<MockFn>>>;

beforeAll(async () => {
    controllers = (await import('@config/container')) as unknown as Record<string, Record<string, jest.Mock<MockFn>>>;
});

let handler: (event: APIGatewayProxyEvent) => Promise<{ statusCode: number; headers?: unknown; body: string }>;

beforeAll(async () => {
    ({ handler } = await import('../lambda'));
});

const send = async (method: string, path: string, body?: unknown, headers: Record<string, string> = {}) => {
    const segments = path.split('/').filter(Boolean);
    const event = {
        httpMethod: method,
        resource: segments.length > 1 ? `/${segments[0]}/{id}${segments.slice(2).map((s) => `/${s}`).join('')}` : path,
        path,
        pathParameters: segments.length > 1 ? { id: segments[1] } : null,
        queryStringParameters: null,
        body: body === undefined ? null : typeof body === 'string' ? body : JSON.stringify(body),
        isBase64Encoded: false,
        headers,
    } as unknown as APIGatewayProxyEvent;
    const result = await handler(event);
    expect(result.headers).toEqual({ 'Content-Type': 'application/json' });
    return { status: result.statusCode, body: JSON.parse(result.body) as unknown };
};

const notFound = { status: 404, body: { errorMessage: 'Not found.' } };

describe('routing', () => {
    let logError: jest.SpiedFunction<typeof logger.error>;

    beforeEach(() => {
        jest.clearAllMocks();
        logError = jest.spyOn(logger, 'error').mockImplementation(() => undefined);
    });

    afterEach(() => logError.mockRestore());

    it('should dispatch GET /health to the health check', async () => {
        expect(await send('GET', '/health')).toEqual({ status: 200, body: { status: 'ok' } });
    });

    it('should only match the health path exactly', async () => {
        expect(await send('GET', '/health/extra')).toEqual(notFound);
    });

    it('should return a JSON 404 for an unknown endpoint', async () => {
        expect(await send('GET', '/unknown')).toEqual(notFound);
        expect(await send('GET', '/')).toEqual(notFound);
    });

    it('should return a JSON 404 below an item path', async () => {
        expect(await send('GET', `/cats/${mockId}/extra`)).toEqual(notFound);
    });

    it('should dispatch GET /cats to the Cat routes', async () => {
        expect((await send('GET', '/cats')).status).toEqual(200);
        expect(controllers['catController'].list).toHaveBeenCalledTimes(1);
    });

    it('should dispatch GET /dogs to the Dog routes', async () => {
        expect((await send('GET', '/dogs')).status).toEqual(200);
        expect(controllers['dogController'].list).toHaveBeenCalledTimes(1);
    });

    it('should map route errors to JSON error responses', async () => {
        const method = controllers['catController'].list;
        method.mockRejectedValueOnce(new NotFoundError('Cat with id x was not found.'));
        expect(await send('GET', '/cats')).toEqual({ status: 404, body: { errorMessage: 'Cat with id x was not found.' } });
        method.mockRejectedValueOnce(new ValidationError('name is required.'));
        expect(await send('GET', '/cats')).toEqual({ status: 400, body: { errorMessage: 'name is required.' } });
        expect(logError).not.toHaveBeenCalled();
    });

    it('should log unexpected errors and answer with a generic 500', async () => {
        const method = controllers['catController'].list;
        const error = new Error('secret details');
        method.mockRejectedValueOnce(error);
        expect(await send('GET', '/cats')).toEqual({ status: 500, body: { errorMessage: 'An unexpected error occurred.' } });
        expect(logError).toHaveBeenCalledWith(expect.any(String), error);
    });

    it('should handle the request in the trace context of its traceparent header', async () => {
        const method = controllers['catController'].list;
        let spanContext: ReturnType<typeof trace.getSpanContext>;
        method.mockImplementationOnce(async () => {
            spanContext = trace.getSpanContext(context.active());
            return [];
        });
        const traceparent = '00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01';
        await send('GET', '/cats', undefined, { 'Traceparent': traceparent });
        expect(spanContext).toMatchObject({ traceId: '4bf92f3577b34da6a3ce929d0e0e4736', spanId: '00f067aa0ba902b7', isRemote: true });
        expect(trace.getSpanContext(context.active())).toBeUndefined();
    });

    it('should return the generic 500 even if the collector stalls', async () => {
        jest.useFakeTimers();
        const stalled = Promise.withResolvers<void>();
        const flush = jest.spyOn(loggerProvider, 'forceFlush').mockReturnValueOnce(stalled.promise);
        const diagnostic = jest.spyOn(console, 'error').mockImplementation(() => undefined);
        try {
            controllers['catController'].list.mockRejectedValueOnce(new Error('database failed'));
            const response = send('GET', '/cats');
            await jest.advanceTimersByTimeAsync(500);
            expect(await response).toEqual({ status: 500, body: { errorMessage: 'An unexpected error occurred.' } });
            expect(flush).toHaveBeenCalledTimes(1);
            expect(diagnostic).toHaveBeenCalledTimes(1);
        } finally {
            stalled.resolve();
            flush.mockRestore();
            diagnostic.mockRestore();
            jest.useRealTimers();
        }
    });

    it('should keep the response when the exporter rejects', async () => {
        const flush = jest.spyOn(loggerProvider, 'forceFlush').mockRejectedValueOnce(new Error('export failed'));
        const diagnostic = jest.spyOn(console, 'error').mockImplementation(() => undefined);
        try {
            expect(await send('GET', '/unknown')).toEqual(notFound);
            expect(diagnostic).toHaveBeenCalledTimes(1);
        } finally {
            diagnostic.mockRestore();
            flush.mockRestore();
        }
    });

    it('should answer a malformed JSON body with a JSON 400', async () => {
        expect(await send('POST', '/cats', '{bad')).toEqual({
            status: 400,
            body: { errorMessage: 'Request body must be valid JSON.' },
        });
        expect(controllers['catController'].post).not.toHaveBeenCalled();
    });
});
