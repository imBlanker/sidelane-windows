/**
 * sidelane-windows: the Windows desktop host for Sidelane (MSAA).
 * The Sidelane core loads it automatically on Windows when it is installed (npm i -g sidelane-windows),
 * or from the path set as "nativeHost" in ~/.sidelane/config.json.
 */
import type { NativeHost, NativeHostModule } from 'sidelane/native-protocol';
import { MsaaHost, spawnDetached as spawnWithHelper } from './msaa-host.js';

export { MsaaHost, ensureHelperExe, HELPER_SOURCE, HELPER_SOURCES } from './msaa-host.js';
export { mapNodes, mapRole, mapWindow } from './map.js';

export const createHost: NativeHostModule['createHost'] = async ({ binDir }: { binDir: string }): Promise<NativeHost> => {
  if (process.platform !== 'win32') throw new Error('sidelane-windows only runs on Windows.');
  return MsaaHost.start(binDir);
};

export const spawnDetached: NonNullable<NativeHostModule['spawnDetached']> = ({ binDir }, command, args) =>
  spawnWithHelper(binDir, command, args);
