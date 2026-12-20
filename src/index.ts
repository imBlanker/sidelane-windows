/**
 * sidelane-windows: the Windows desktop host for Sidelane (MSAA).
 * The Sidelane core loads it automatically on Windows when it is installed (npm i -g sidelane-windows),
 * or from the path set as "nativeHost" in ~/.sidelane/config.json.
 */
import type { NativeHost, NativeHostModule } from 'sidelane/native-protocol';
import { JsonLinesProcess } from 'sidelane/jsonl';
import { ensureHelperExe, MsaaHost, spawnDetached as spawnWithHelper } from './msaa-host.js';

export { MsaaHost, ensureHelperExe, HELPER_SOURCE, HELPER_SOURCES } from './msaa-host.js';
export { mapNodes, mapRole, mapWindow } from './map.js';

/** Dedicated UI only. No desktop RPC, activity hooks, recovery or previews in this process. */
export const askRemoteConsent: NonNullable<NativeHostModule['askRemoteConsent']> = async ({ binDir, destination, signal }, req) => {
  const exe = await ensureHelperExe(binDir);
  signal.throwIfAborted();
  const rpc = await JsonLinesProcess.start(exe, ['--prompt-only'], 'Windows consent prompt');
  const cancel = () => rpc.close();
  signal.addEventListener('abort', cancel, { once: true });
  try {
    signal.throwIfAborted();
    const r = await rpc.call<{ decision: string }>('askRemoteConsent', { ...req, destination }, req.timeoutMs + 2000);
    return r.decision === 'allow-once' || r.decision === 'timeout' ? r.decision : 'deny-once';
  } finally {
    signal.removeEventListener('abort', cancel);
    rpc.close();
  }
};

export const createHost: NativeHostModule['createHost'] = async ({ binDir }: { binDir: string }): Promise<NativeHost> => {
  if (process.platform !== 'win32') throw new Error('sidelane-windows only runs on Windows.');
  return MsaaHost.start(binDir);
};

export const spawnDetached: NonNullable<NativeHostModule['spawnDetached']> = ({ binDir }, command, args) =>
  spawnWithHelper(binDir, command, args);
