import React, { useState } from 'react';
import { Check, Copy, Download, Laptop } from 'lucide-react';
import { MAC_FIRST_RUN_COMMANDS, agentDownloadUrl } from '../../lib/agentDownloads';

/** A Terminal command with a copy button: the Mac agent's first start is typed, not clicked. */
function CommandLine({ command }: { command: string }) {
  const [copied, setCopied] = useState(false);

  const copy = () => {
    navigator.clipboard
      ?.writeText(command)
      .then(() => {
        setCopied(true);
        window.setTimeout(() => setCopied(false), 1800);
      })
      .catch(() => undefined);
  };

  return (
    <div className="mt-1.5 flex items-center gap-2 rounded-lg bg-slate-100 dark:bg-slate-800 px-3 py-2">
      <code className="flex-1 min-w-0 break-all font-mono text-xs text-slate-900 dark:text-slate-200 select-all">
        {command}
      </code>
      <button
        type="button"
        onClick={copy}
        aria-label={`Copy ${command}`}
        className="shrink-0 p-1.5 rounded-md text-slate-500 hover:text-slate-900 dark:hover:text-white hover:bg-slate-200 dark:hover:bg-slate-700"
      >
        {copied ? <Check className="w-3.5 h-3.5" /> : <Copy className="w-3.5 h-3.5" />}
      </button>
    </div>
  );
}

/**
 * Downloads for the native macOS agent (Apple silicon and Intel), published with each agent release. The agent is not
 * signed or notarized (T14), so the steps include clearing the download's quarantine mark in Terminal.
 */
export function MacAgentDownloadCard() {
  return (
    <div className="rounded-2xl border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-5 sm:p-6 space-y-4">
      <div className="flex items-center gap-2.5">
        <Laptop className="w-5 h-5 text-blue-600 dark:text-blue-400" />
        <div>
          <h2 className="text-base font-semibold text-slate-900 dark:text-white">DeskBridge agent for Mac (preview)</h2>
          <p className="text-xs text-slate-500 dark:text-slate-400">
            macOS 13 or later. Runs from Terminal; no installer, no admin rights.
          </p>
        </div>
      </div>

      <div className="grid gap-2 sm:grid-cols-2">
        <a
          href={agentDownloadUrl('macosArm64')}
          className="min-h-[48px] px-4 py-3 rounded-xl bg-blue-600 hover:bg-blue-700 text-white text-sm font-semibold flex items-center justify-between transition-colors"
        >
          <span>Apple silicon (M1 and later)</span>
          <Download className="w-4 h-4" />
        </a>
        <a
          href={agentDownloadUrl('macosX64')}
          className="min-h-[48px] px-4 py-3 rounded-xl border border-slate-300 dark:border-slate-700 text-slate-900 dark:text-white hover:bg-slate-50 dark:hover:bg-slate-800 text-sm font-semibold flex items-center justify-between transition-colors"
        >
          <span>Intel Mac</span>
          <Download className="w-4 h-4" />
        </a>
      </div>
      <p className="text-xs text-slate-500 dark:text-slate-400">
        Not sure which? Apple menu &gt; About This Mac shows &ldquo;Chip: Apple M&hellip;&rdquo; for Apple silicon, or an
        Intel processor.
      </p>

      <ol className="space-y-3 text-sm text-slate-600 dark:text-slate-400 list-decimal list-inside">
        <li>
          Download on the Mac you want to control. Safari unzips it into a <strong>DeskBridge</strong> folder in Downloads
          (otherwise double-click the zip). Move that folder to your home folder and keep it there.
        </li>
        <li>
          The agent isn&apos;t signed by Apple yet, so macOS blocks it with &ldquo;cannot be opened&rdquo; or &ldquo;Apple
          could not verify&hellip;&rdquo;. Open Terminal (Applications &gt; Utilities) and run this once to tell macOS you
          trust this download, then start the agent:
          <CommandLine command={MAC_FIRST_RUN_COMMANDS.trust} />
          <CommandLine command={MAC_FIRST_RUN_COMMANDS.run} />
        </li>
        <li>Paste a link from Add a PC when the agent asks.</li>
        <li>
          Allow Screen Recording and Accessibility when macOS asks (System Settings &gt; Privacy &amp; Security), then
          press Ctrl+C in Terminal and run the agent again.
        </li>
        <li>
          To start it at login (macOS may ask for the two permissions once more after the next login):
          <CommandLine command={MAC_FIRST_RUN_COMMANDS.autostart} />
        </li>
      </ol>

      <p className="text-xs text-slate-500 dark:text-slate-400">
        No audio, direct connection or H.264 on the Mac yet. To update, quit the agent, replace the folder and run the two
        commands in step 2 again; pairing is kept.
      </p>
    </div>
  );
}
