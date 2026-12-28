
import { CreateTableCommand, DynamoDBClient, waitUntilTableExists } from '@aws-sdk/client-dynamodb';
import { dynamoDbClientConfig } from '@config/container';
import { env } from '@models';
import { NotEmulatorError, TIMEOUT_MS, waitForEmulator } from './waitForEmulator';

const storeNames = (): string[] =>
  [
    env.DYNAMODB_TABLE_NAME_ANIMALS,
  ]
    .filter((name, index, names) => names.indexOf(name) === index)
    .sort();

const bootstrap = async (abortSignal: AbortSignal): Promise<void> => {
  if (!env.AWS_ENDPOINT_URL_DYNAMODB) {
    throw new NotEmulatorError('AWS_ENDPOINT_URL_DYNAMODB is not set; refusing to create tables outside the emulator.');
  }
  const client = new DynamoDBClient(dynamoDbClientConfig);
  try {
    for (const name of storeNames()) {
      try {
        await client.send(
          new CreateTableCommand({
            TableName: name,
            AttributeDefinitions: [{ AttributeName: 'id', AttributeType: 'S' }],
            KeySchema: [{ AttributeName: 'id', KeyType: 'HASH' }],
            BillingMode: 'PAY_PER_REQUEST',
          }),
          { abortSignal },
        );
      } catch (error) {
        if (error?.name !== 'ResourceInUseException') {
          throw error;
        }
      }
      await waitUntilTableExists({ client, maxWaitTime: 30, abortSignal }, { TableName: name });
    }
  } finally {
    client.destroy();
  }
};

const main = async (): Promise<void> => {
  await waitForEmulator(bootstrap);
  console.log('Emulator is ready.');
};

main().catch((error: unknown) => {
  // SDK errors can include credentials and connection settings.
  console.error(
    error instanceof NotEmulatorError ? error.message : `The emulator was not ready within ${TIMEOUT_MS / 1000} s.`,
  );
  process.exit(1);
});
