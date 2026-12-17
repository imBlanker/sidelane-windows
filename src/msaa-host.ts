import { execFile } from 'node:child_process';
import { createHash } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { JsonLinesProcess } from 'sidelane/jsonl';
import type {
  ActivityReport,
  ConsentDecision,
  ConsentRequest,
  Coverage,
  Expect,
  FocusState,
  Guard,
  NativeHost,
  NativeNodeWithStates,
  Renderable,
  ScrollDetail,
  ScrollOp,
  WindowInfo,
} from 'sidelane/native-protocol';
import { mapNodes, mapWindow, type MsaaNode, type MsaaWindow } from './map.js';

const SOURCE_DIR = fileURLToPath(new URL('../native/win/', import.meta.url));
/** The helper's C# sources, compiled together (SidelaneWin.cs holds Main). */
export const HELPER_SOURCES = ['SidelaneWin.cs', 'Win32.cs', 'Ghosts.cs', 'Ui.cs', 'Prompts.cs', 'Scroll.cs', 'EventLog.cs'].map((f) => join(SOURCE_DIR, f));
/** @deprecated kept for compatibility: the entry file of HELPER_SOURCES. */
export const HELPER_SOURCE = HELPER_SOURCES[0];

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
 * the .NET Framework 4.x C# compiler is part of Windows. Cached by the hash of all sources.
 */
export async function ensureHelperExe(binDir: string, sources = HELPER_SOURCES): Promise<string> {
  const h = createHash('sha256');
  for (const s of sources) h.update(readFileSync(s));
  const exe = join(binDir, `SidelaneWin-${h.digest('hex').slice(0, 12)}.exe`);
  if (existsSync(exe)) return exe;
  mkdirSync(binDir, { recursive: true });
  const refs = ['Accessibility.dll', 'System.Web.Extensions.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll'].map((r) => `/r:${r}`);
  await new Promise<void>((resolve, reject) => {
    execFile(csc(), ['/nologo', '/codepage:65001', '/optimize+', `/out:${exe}`, ...refs, ...sources], { windowsHide: true }, (err, stdout) =>
      err ? reject(new Error(`compiling the Windows helper failed: ${stdout || err.message}`)) : resolve(),
    );
  });
  return exe;
}

/**
 * Smart App Control (and WDAC policies built on it) refuse to run unsigned programs such as the locally
 * compiled helper. Detect it so the user gets a clear explanation instead of a cryptic spawn error.
 */
function smartAppControlOn(): Promise<boolean> {
  return new Promise((resolve) => {
    execFile(
      'reg',
      ['query', 'HKLM\\SYSTEM\\CurrentControlSet\\Control\\CI\\Policy', '/v', 'VerifiedAndReputablePolicyState'],
      { windowsHide: true },
      (err, stdout) => resolve(!err && /0x1\b/.test(stdout)),
    );
  });
}

async function explainStartFailure(e: Error): Promise<Error> {
  if (await smartAppControlOn()) {
    return new Error(
      `${e.message}\nSmart App Control is ON: Windows refuses to run the locally compiled (unsigned) Sidelane helper. ` +
        'The desktop tools cannot work while it is on; the browser tools are not affected.',
    );
  }
  return e;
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
 * Chromium window are used (accDoDefaultAction, put_accValue; see native/win/lab/FocusLab.cs). No input
 * is ever injected: the user's mouse, keyboard and clipboard are never touched.
 */
export class MsaaHost implements NativeHost {
  readonly platform = 'windows-msaa';
  /** MSAA role per ref of the last snapshot, per window: lets the helper verify refs are not stale. */
  private readonly roles = new Map<string, Map<string, number>>();

  private constructor(private readonly rpc: JsonLinesProcess) {}

  static async start(binDir: string): Promise<MsaaHost> {
    let exe: string;
    try {
      exe = await ensureHelperExe(binDir);
      // The helper persists ghosted windows next to this path (ghost-state-PID.json), so a successor can
      // restore them if it ever dies. Detached: a hard kill of the server must not kill the helper before
      // it has given every window back (it exits by itself when its stdin closes).
      return new MsaaHost(
        await JsonLinesProcess.start(exe, [join(binDir, '..', 'ghost-state.json')], 'Windows helper', { detached: true }),
      );
    } catch (e) {
      throw await explainStartFailure(e as Error);
    }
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

  async screenshot(windowId: string): Promise<{ png: string; mimeType?: string }> {
    const s = await this.rpc.call<{ png: string; mime?: string }>('screenshot', { hwnd: this.hwnd(windowId) }, 20_000);
    return { png: s.png, mimeType: s.mime ?? 'image/png' };
  }

  /** Background scrolling through IAccessible2 (see Scroll.cs): never a real wheel. */
  async scroll(windowId: string, op: ScrollOp): Promise<{ guard: Guard; detail?: ScrollDetail }> {
    const { expect, ...rest } = op;
    const ref = 'ref' in rest ? rest.ref : undefined;
    const r = await this.rpc.call<{ guard: RawGuard; detail?: ScrollDetail }>(
      'scroll',
      { hwnd: this.hwnd(windowId), ...rest, ...(ref !== undefined ? this.expectArgs(windowId, ref, expect) : {}) },
      30_000,
    );
    return { guard: this.guard(r.guard), detail: r.detail ?? undefined };
  }

  /** Ghost mode for minimized/covered windows (see Ghosts.cs). */
  ensureRenderable(windowId: string): Promise<Renderable> {
    return this.rpc.call('ensureRenderable', { hwnd: this.hwnd(windowId) });
  }

  async release(windowId: string): Promise<void> {
    await this.rpc.call('release', { hwnd: this.hwnd(windowId) });
  }

  /** Raw-input attribution of the user's / other programs' key and button presses (see Ui.cs, Activity). */
  activity(windowIds: string[]): Promise<ActivityReport> {
    return this.rpc.call('activity', { hwnds: windowIds.map((id) => this.hwnd(id)) });
  }

  /** Non-activating prompt in the corner of the user's screen (see Prompts.cs, ConsentPrompt). */
  async askConsent(req: ConsentRequest): Promise<ConsentDecision> {
    const r = await this.rpc.call<{ decision: ConsentDecision }>('askConsent', { ...req }, req.timeoutMs + 15_000);
    return r.decision;
  }

  async configure(opts: { preview?: boolean }): Promise<void> {
    await this.rpc.call('configure', opts);
  }

  close(): void {
    this.rpc.close();
  }
}

/**
 * Start a program outside the caller's job object (when the job allows breakaway) and outside its
 * process tree, through the helper's --spawn mode: Node itself cannot request job breakaway.
 */
export async function spawnDetached(binDir: string, command: string, args: string[]): Promise<{ pid: number; breakaway: boolean }> {
  const exe = await ensureHelperExe(binDir).catch(async (e) => {
    throw await explainStartFailure(e as Error);
  });
  return new Promise((resolve, reject) => {
    execFile(exe, ['--spawn', command, ...args], { windowsHide: true }, (err, stdout) => {
      let r: { pid?: number; breakaway?: boolean; error?: string } = {};
      try {
        r = JSON.parse(stdout.trim().split('\n').pop() ?? '{}');
      } catch {
        /* reported below */
      }
      if (err || !r.pid) reject(new Error(`could not start ${command}: ${r.error ?? err?.message ?? stdout}`));
      else resolve({ pid: r.pid, breakaway: !!r.breakaway });
    });
  });
}
