// Runs a real Postgres from node_modules for local development (`make db`). Data is kept in db/.pgdata.
// The app applies migrations itself when it starts.
import { existsSync } from 'node:fs';
import path from 'node:path';
import EmbeddedPostgres from 'embedded-postgres';

const PORT = 54330;
const databaseDir = path.resolve(import.meta.dirname, '.pgdata');

const postgres = new EmbeddedPostgres({
  databaseDir,
  port: PORT,
  user: 'postgres',
  password: 'postgres',
  persistent: true,
  postgresFlags: ['-c', 'listen_addresses=localhost'],
  onLog: () => {},
});

const isNew = !existsSync(path.join(databaseDir, 'PG_VERSION'));
if (isNew) await postgres.initialise();
await postgres.start();
if (isNew) await postgres.createDatabase('finance_dev');

console.log(`Database ready at postgres://postgres:postgres@localhost:${PORT}/finance_dev (Ctrl+C to stop)`);

for (const signal of ['SIGINT', 'SIGTERM']) {
  process.on(signal, async () => {
    await postgres.stop();
    process.exit(0);
  });
}
