
import { env } from '@models';
import { NotEmulatorError, TIMEOUT_MS, waitForEmulator } from './waitForEmulator';

const bootstrap = async (abortSignal: AbortSignal): Promise<void> => {
  const host = env.FIRESTORE_EMULATOR_HOST;
  if (!host) {
    throw new NotEmulatorError('FIRESTORE_EMULATOR_HOST is not set; refusing to run outside the emulator.');
  }
  const response = await fetch(`http://${host}/`, { signal: AbortSignal.any([abortSignal, AbortSignal.timeout(5_000)]) });
  if ((await response.text()).trim() !== 'Ok') {
    throw new Error('Unexpected response from the Firestore emulator.');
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
