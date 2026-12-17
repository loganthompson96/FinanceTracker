// Starts a throwaway Postgres, runs the given command with TEST_DATABASE_URL pointing at it, then removes it.
// Used by `make test`: node db/with-test-db.js dotnet test
import { spawn } from 'node:child_process';
import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import EmbeddedPostgres from 'embedded-postgres';

const PORT = 54331;
const [command, ...args] = process.argv.slice(2);
if (!command) {
  console.error('Usage: node db/with-test-db.js <command> [args...]');
  process.exit(2);
}

const databaseDir = mkdtempSync(path.join(tmpdir(), 'ft-test-pg-'));
const postgres = new EmbeddedPostgres({
  databaseDir,
  port: PORT,
  user: 'postgres',
  password: 'postgres',
  persistent: false,
  postgresFlags: ['-c', 'listen_addresses=localhost', '-c', 'fsync=off'],
  onLog: () => {},
});

let code = 1;
try {
  await postgres.initialise();
  await postgres.start();
  const env = { ...process.env, TEST_DATABASE_URL: `postgres://postgres:postgres@localhost:${PORT}/postgres` };
  code = await new Promise((resolve) => {
    const child = spawn(command, args, { stdio: 'inherit', env });
    child.on('exit', (exitCode) => resolve(exitCode ?? 1));
    child.on('error', (error) => { console.error(error.message); resolve(1); });
  });
} finally {
  await postgres.stop().catch(() => {});
  rmSync(databaseDir, { recursive: true, force: true });
}
process.exit(code);
