
import { CosmosClient, PartitionKeyKind } from '@azure/cosmos';
import { cosmosClientOptions } from '@config/container';
import { env } from '@models';
import { NotEmulatorError, TIMEOUT_MS, waitForEmulator } from './waitForEmulator';

const storeNames = (): string[] =>
  [
    env.COSMOS_CONTAINER_ANIMALS,
  ]
    .filter((name, index, names) => names.indexOf(name) === index)
    .sort();

const bootstrap = async (abortSignal: AbortSignal): Promise<void> => {
  if (!env.COSMOS_DB_EMULATOR) {
    throw new NotEmulatorError('COSMOS_DB_EMULATOR is not true; refusing to create containers outside the emulator.');
  }
  const client = new CosmosClient(cosmosClientOptions(env));
  try {
    const { database } = await client.databases.createIfNotExists(
      { id: env.COSMOS_DB_DATABASE_NAME },
      { abortSignal },
    );
    for (const name of storeNames()) {
      // The emulator stores the definition as sent, and SDKs in other languages require its kind.
      await database.containers.createIfNotExists(
        { id: name, partitionKey: { paths: ['/id'], kind: PartitionKeyKind.Hash } },
        { abortSignal },
      );
    }
  } finally {
    client.dispose();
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
