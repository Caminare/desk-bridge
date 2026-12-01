import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { AGENT_ASSETS, AGENT_RELEASES_URL, MAC_FIRST_RUN_COMMANDS, agentDownloadUrl } from '../src/lib/agentDownloads';

const read = (path: string) => readFileSync(new URL(`../${path}`, import.meta.url), 'utf8');

test('every Host tab download is an asset the release workflow publishes', () => {
  const release = read('.github/workflows/agent-release.yml');
  const assetsLine = release.match(/^\s*ASSETS:\s*(.+)$/m);
  assert.ok(assetsLine, 'agent-release.yml defines ASSETS');
  const published = assetsLine[1].trim().split(/\s+/);
  assert.deepEqual([...published].sort(), Object.values(AGENT_ASSETS).sort());
});

test('the packaging scripts produce the asset names the Host tab links to', () => {
  assert.match(read('agent/windows/eng/package-release.ps1'), new RegExp(`'${AGENT_ASSETS.windowsX64}'`));
  const mac = read('agent/macos/eng/package-release.sh');
  assert.match(mac, new RegExp(`osx-arm64\\) zip_name="${AGENT_ASSETS.macosArm64}"`));
  assert.match(mac, new RegExp(`osx-x64\\) zip_name="${AGENT_ASSETS.macosX64}"`));
});

test('download links resolve through the latest release', () => {
  assert.equal(
    agentDownloadUrl('macosArm64'),
    `${AGENT_RELEASES_URL}/latest/download/deskbridge-agent-macos-arm64.zip`,
  );
  assert.equal(
    agentDownloadUrl('windowsX64'),
    'https://github.com/Caminare/desk-bridge/releases/latest/download/deskbridge-agent-win-x64.zip',
  );
});

test('the Mac first-run commands match the folder the zip unpacks to and the read-me', () => {
  const readMe = read('agent/macos/READ-ME-FIRST.txt');
  for (const command of Object.values(MAC_FIRST_RUN_COMMANDS)) {
    assert.ok(readMe.includes(command), `READ-ME-FIRST.txt shows: ${command}`);
    assert.ok(command.includes('~/DeskBridge'), `${command} uses ~/DeskBridge`);
  }
  // The zip's single top-level folder is DeskBridge (ditto --keepParent of the staged DeskBridge folder).
  assert.match(read('agent/macos/eng/package-release.sh'), /stage="\$work\/DeskBridge"/);
});
