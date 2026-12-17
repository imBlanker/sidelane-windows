import { execFile } from 'node:child_process';
import { createHash } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { JsonLinesProcess } from 'sidelane/jsonl';
import type { Coverage, Expect, FocusState, Guard, NativeHost, NativeNodeWithStates, Renderable, WindowInfo } from 'sidelane/native-protocol';
import { mapNodes, mapWindow, type MsaaNode, type MsaaWindow } from './map.js';

export const HELPER_SOURCE = fileURLToPath(new URL('../native/win/SidelaneWin.cs', import.meta.url));

function csc(): string {
  const win = process.env.WINDIR || 'C:\\Windows';
  for (const fw of ['Framework64', 'Framework']) {
    const p = join(win, 'Microsoft.NET', fw, 'v4.0.30319', 'csc.exe');
    if (existsSync(p)) return p;
  }
  throw new Error('C# compiler of the .NET Framework 4.x (csc.exe) not found; it ships with every Windows 10/11.');
}

/**
 * Compile the helper from source on first use (no prebuilt binaries in the repo, nothing to download):
 * the .NET Framework 4.x C# compiler is part of Windows. Cached by source hash.
 */
export async function ensureHelperExe(binDir: string, source = HELPER_SOURCE): Promise<string> {
  const hash = createHash('sha256').update(readFileSync(source)).digest('hex').slice(0, 12);
  const exe = join(binDir, `SidelaneWin-${hash}.exe`);
  if (existsSync(exe)) return exe;
  mkdirSync(binDir, { recursive: true });
  const refs = ['Accessibility.dll', 'System.Web.Extensions.dll', 'System.Drawing.dll'].map((r) => `/r:${r}`);
  await new Promise<void>((resolve, reject) => {
    execFile(csc(), ['/nologo', '/codepage:65001', '/optimize+', `/out:${exe}`, ...refs, source], { windowsHide: true }, (err, stdout) =>
      err ? reject(new Error(`compiling the Windows helper failed: ${stdout || err.message}`)) : resolve(),
    );
  });
  return exe;
}

interface RawGuard {
  foregroundBefore: number;
  foregroundAfter: number;
  userInputDuring: boolean;
  targetActivated: boolean;
  restored: boolean;
}

/**
 * Windows desktop host: MSAA through SidelaneWin.exe. Only channels measured NOT to activate a
 * Chromium window are used (accDoDefaultAction, put_accValue; see native/win/lab/FocusLab.cs).
 */
export class MsaaHost implements NativeHost {
  readonly platform = 'windows-msaa';
  /** MSAA role per ref of the last snapshot, per window: lets the helper verify refs are not stale. */
  private readonly roles = new Map<string, Map<string, number>>();

  private constructor(private readonly rpc: JsonLinesProcess) {}

  static async start(binDir: string): Promise<MsaaHost> {
    const exe = await ensureHelperExe(binDir);
    // The helper persists ghosted windows here, so a successor can restore them if it ever crashes.
    return new MsaaHost(await JsonLinesProcess.start(exe, [join(binDir, '..', 'ghost-state.json')], 'Windows helper'));
  }

  private hwnd(windowId: string): number {
    return Number(windowId);
  }

  private expectArgs(windowId: string, ref: string, expect?: Expect): Record<string, unknown> {
    const role = this.roles.get(windowId)?.get(ref);
    return { expectRole: role ?? null, expectName: expect?.name ?? null };
  }

  private guard(g: RawGuard): Guard {
    return { targetActivated: g.targetActivated, userInputDuring: g.userInputDuring, restored: g.restored };
  }

  async windows(query?: string): Promise<WindowInfo[]> {
    const wins = await this.rpc.call<MsaaWindow[]>('windows', query ? { query } : {});
    return wins.map(mapWindow);
  }

  async focusState(): Promise<FocusState> {
    const f = await this.rpc.call<{ foreground: number; foregroundRoot: number }>('focusState');
    return { activeWindowId: f.foregroundRoot ? String(f.foregroundRoot) : null };
  }

  coverage(windowId: string): Promise<Coverage> {
    return this.rpc.call('coverage', { hwnd: this.hwnd(windowId) });
  }

  async snapshot(windowId: string, maxNodes: number): Promise<{ title: string; nodes: NativeNodeWithStates[] }> {
    const s = await this.rpc.call<{ title: string; nodes: MsaaNode[] }>('snapshot', { hwnd: this.hwnd(windowId), maxNodes }, 30_000);
    this.roles.set(windowId, new Map(s.nodes.map((n) => [n.ref, n.role])));
    return { title: s.title, nodes: mapNodes(s.nodes) };
  }

  async click(windowId: string, ref: string, expect: Expect): Promise<{ guard: Guard }> {
    const r = await this.rpc.call<{ guard: RawGuard }>('click', { hwnd: this.hwnd(windowId), ref, ...this.expectArgs(windowId, ref, expect) });
    return { guard: this.guard(r.guard) };
  }

  async setValue(windowId: string, ref: string, value: string, expect: Expect): Promise<{ guard: Guard }> {
    const r = await this.rpc.call<{ guard: RawGuard }>('setValue', {
      hwnd: this.hwnd(windowId),
      ref,
      value,
      ...this.expectArgs(windowId, ref, expect),
    });
    return { guard: this.guard(r.guard) };
  }

  readValue(windowId: string, ref: string): Promise<string> {
    return this.rpc.call('readValue', { hwnd: this.hwnd(windowId), ref });
  }

  screenshot(windowId: string): Promise<{ png: string }> {
    return this.rpc.call('screenshot', { hwnd: this.hwnd(windowId) }, 20_000);
  }

  /** Ghost mode for minimized/covered windows (see SidelaneWin.cs, Ghosts). */
  ensureRenderable(windowId: string): Promise<Renderable> {
    return this.rpc.call('ensureRenderable', { hwnd: this.hwnd(windowId) });
  }

  async release(windowId: string): Promise<void> {
    await this.rpc.call('release', { hwnd: this.hwnd(windowId) });
  }

  close(): void {
    this.rpc.close();
  }
}
