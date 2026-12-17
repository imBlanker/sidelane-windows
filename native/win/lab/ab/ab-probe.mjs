// Runs INSIDE an invisible desktop (HiddenRun.exe). Same Chromium page, same actions, two tools:
// Sidelane (MSAA) and DeepSeek Harness computer use (cua-mcp, Windows provider). The page's detector
// window B holds activation; "fe" counts how often the target window A got activated (focus events).
import { spawn, execSync } from 'node:child_process';
import { appendFileSync, mkdtempSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { tmpdir } from 'node:os';
import { pathToFileURL } from 'node:url';
import { join } from 'node:path';
import { MsaaHost } from '../../../../dist/msaa-host.js';


// The MCP client SDK comes with the sidelane core (a dependency of this package).
const sdk = createRequire(new URL(import.meta.resolve('sidelane/package.json')));
const { Client } = await import(pathToFileURL(sdk.resolve('@modelcontextprotocol/sdk/client/index.js')).href);
const { StdioClientTransport } = await import(pathToFileURL(sdk.resolve('@modelcontextprotocol/sdk/client/stdio.js')).href);
const DIR = process.env.AB_DIR;
const OUT = join(DIR, 'ab-results.jsonl');
const CHROME = process.env.AB_CHROME;
writeFileSync(OUT, '');
const out = (o) => appendFileSync(OUT, JSON.stringify(o) + '\n');
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
let chrome;
try {
  const host = await MsaaHost.start(join(DIR, 'bin'));
  const profile = mkdtempSync(join(tmpdir(), 'sl-ab-chrome-'));
  chrome = spawn(CHROME, [`--user-data-dir=${profile}`, '--no-first-run', '--no-default-browser-check', '--disable-gpu',
    '--force-renderer-accessibility', '--disable-popup-blocking', '--window-position=0,0', '--window-size=900,700',
    `--app=file:///${join(DIR, 'page.html').replace(/\\/g, '/')}`], { stdio: 'ignore' });
  let win;
  for (let i = 0; i < 100 && !win; i++) { await sleep(200); win = (await host.windows('LAB ')).find((w) => w.title.startsWith('LAB ')); }
  if (!win) throw new Error('lab window not found');
  await sleep(1500);
  const counters = async () => {
    const t = (await host.windows('LAB ')).find((w) => w.id === win.id)?.title ?? '';
    const m = Object.fromEntries([...t.matchAll(/(\w+)=([^ ]*)/g)].map((x) => [x[1], x[2]]));
    return { d: +m.d, b: +m.b, t: +m.t, v: m.v, hf: +m.hf, fe: +m.fe, iv: +m.iv, ev: m.ev };
  };
  const snapNodes = async () => (await host.snapshot(win.id, 400)).nodes;
  // open the detector window B (Sidelane MSAA default action: measured not to activate A)
  const openB = (await snapNodes()).find((n) => n.role === 'button' && n.name === 'open B');
  await host.click(win.id, openB.ref, { role: 'button', name: 'open B' });
  await sleep(2500);
  out({ step: 'detector ready', ...(await counters()) });

  const measure = async (tool, action, fn) => {
    const before = await counters();
    let result, error;
    try { result = await fn(); } catch (e) { error = String(e.message ?? e).slice(0, 300); }
    await sleep(1800);
    const after = await counters();
    out({ tool, action, activatedTarget: after.fe > before.fe, fe: `${before.fe}->${after.fe}`, effect: { d: after.d - before.d, b: after.b - before.b, v: after.v, iv: after.iv - before.iv }, result, error });
  };

  // ---------------- Sidelane (MSAA)
  let nodes = await snapNodes();
  const sl = (pred) => nodes.find(pred);
  const slBtn = sl((n) => n.role === 'button' && n.name === 'real button');
  const slDiv = sl((n) => /div with onclick/.test(n.name));
  const slIn = sl((n) => n.role === 'textbox' && n.name === 'Name') ?? sl((n) => n.role === 'textbox');
  out({ step: 'sidelane textboxes', list: nodes.filter((n) => n.role === 'textbox').map((n) => [n.ref, n.name, JSON.stringify(n.states)]) });
  await measure('sidelane', 'default action on <button>', async () => (await host.click(win.id, slBtn.ref, { role: 'button', name: 'real button' })).guard);
  if (slDiv) await measure('sidelane', 'default action on onclick <div>', async () => (await host.click(win.id, slDiv.ref, { role: slDiv.role, name: slDiv.name })).guard);
  await measure('sidelane', 'set value of <input>', async () => (await host.setValue(win.id, slIn.ref, 'sidelane', { role: 'textbox' })).guard);

  // ---------------- DeepSeek Harness computer use (cua-mcp)
  const t = new StdioClientTransport({ command: process.execPath, args: [process.env.DSH_JS, '--profile', 'cua-mcp'],
    env: { ...process.env, DSH_HOME: join(DIR, 'dsh-home'), DSH_CUA_CONSENT: 'allow', DSH_PERMISSION_MODE: 'danger-full-access' }, stderr: 'pipe' });
  let dshErr = ''; t.stderr?.on('data', (d) => (dshErr += d));
  const c = new Client({ name: 'ab', version: '1' });
  await c.connect(t);
  const run = async (code) => {
    const r = await c.callTool({ name: 'cua_run_code', arguments: { description: 'A/B lab', code, timeoutMs: 60000 } }, undefined, { timeout: 120000 });
    return { isError: !!r.isError, text: r.content.map((x) => x.text ?? `[${x.type}]`).join('\n').slice(0, 4000) };
  };
  const sel = await run(`const apps = await cua.listApps();
inspect('apps: ' + JSON.stringify(apps.filter((a) => /chrom|LAB/i.test(a.name + ' ' + a.id)).map((a) => [a.id, a.name])));
let found = null;
for (const a of apps.filter((a) => /chrom|LAB/i.test(a.name + ' ' + a.id))) {
  const app = await cua.getApp(a.id);
  const w = (await app.getWindows()).find((x) => x.title.startsWith('LAB '));
  if (w) { found = { app, w }; break; }
}
inspect('selected: ' + JSON.stringify(found && found.w));
globalThis.win = await found.app.getWindow(found.w.windowId);
inspect(await win.getAccessibilityTree({ maxElements: 400 }));`);
  writeFileSync(join(DIR, 'dsh-tree.txt'), sel.text);
  const idOf = (re) => { const line = sel.text.split('\n').find((l) => re.test(l)); const m = line && /\[([^\]\s]+)\]/.exec(line); return m?.[1]; };
  const dBtn = idOf(/Button[^\n]*"real button"/), dDiv = idOf(/Group automationId="d"/), dIn = idOf(/Edit[^\n]*automationId="n"/);
  out({ step: 'dsh tree', ok: !sel.isError, ids: { dBtn, dDiv, dIn } });
  const act = (code) => async () => run(`inspect(JSON.stringify(${code}))`);
  if (dBtn) await measure('dsh', 'invoke(<button>)  [UIA, level 4]', act(`await win.invoke(${JSON.stringify(dBtn)})`));
  if (dDiv) await measure('dsh', 'invoke(onclick <div>)  [UIA, level 4]', act(`await win.invoke(${JSON.stringify(dDiv)})`));
  if (dBtn) await measure('dsh', 'click(<button> element)  [posted mouse, level 4]', act(`await win.click(${JSON.stringify(dBtn)})`));
  if (dDiv) await measure('dsh', 'click(<div> element)  [posted mouse, level 4]', act(`await win.click(${JSON.stringify(dDiv)})`));
  if (dIn) await measure('dsh', 'setValue(<input>)  [UIA, level 4]', act(`await win.setValue(${JSON.stringify(dIn)}, 'dsh')`));
  if (dIn) await measure('dsh', 'click(<input>) + typeText  [posted, level 4]', act(`[await win.click(${JSON.stringify(dIn)}), await win.typeText('x')]`));
  await c.close();
  out({ step: 'dsh stderr tail', text: dshErr.slice(-600) });
  host.close();
} catch (e) {
  out({ fatal: String(e.stack ?? e) });
} finally {
  if (chrome?.pid) try { execSync(`taskkill /F /T /PID ${chrome.pid}`, { stdio: 'ignore' }); } catch {}
  for (const p of ['dsh-cua-windows.exe']) try { execSync(`taskkill /F /IM ${p}`, { stdio: 'ignore' }); } catch {}
}






