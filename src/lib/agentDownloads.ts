/**
 * Native agent downloads: GitHub release assets that CI publishes on agent-vX.Y.Z tags (.github/workflows/agent-release.yml).
 * The asset names carry no version, so releases/latest/download always resolves to the newest non-prerelease agent.
 */
export const AGENT_RELEASES_URL = 'https://github.com/Caminare/desk-bridge/releases';

export const AGENT_ASSETS = {
  windowsX64: 'deskbridge-agent-win-x64.zip',
  macosArm64: 'deskbridge-agent-macos-arm64.zip',
  macosX64: 'deskbridge-agent-macos-x64.zip',
} as const;

export type AgentAsset = keyof typeof AGENT_ASSETS;

export function agentDownloadUrl(asset: AgentAsset): string {
  return `${AGENT_RELEASES_URL}/latest/download/${AGENT_ASSETS[asset]}`;
}

/** Terminal commands for the Mac agent's first start, in the order the Host tab shows them. */
export const MAC_FIRST_RUN_COMMANDS = {
  // Removes the "downloaded from the internet" mark: the agent isn't signed or notarized, so Gatekeeper blocks it otherwise.
  trust: 'xattr -dr com.apple.quarantine ~/DeskBridge',
  run: '~/DeskBridge/DeskBridge.Agent',
  autostart: '~/DeskBridge/DeskBridge.Agent --autostart on',
} as const;
