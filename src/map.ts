/**
 * MSAA (oleacc) -> Sidelane's platform-neutral node model. Pure functions, unit-tested.
 */
import type { NativeNodeWithStates, NodeRole, WindowInfo } from 'sidelane/native-protocol';

/** Raw node as reported by SidelaneWin.exe. */
export interface MsaaNode {
  ref: string;
  depth: number;
  role: number;
  state: number;
  name: string;
  value: string;
  defaultAction: string;
  rect: number[];
}

export interface MsaaWindow {
  hwnd: number;
  title: string;
  className: string;
  pid: number;
  exe: string;
  exePath?: string;
  elevated?: boolean;
  minimized: boolean;
  rect: number[];
}

// MSAA roles (oleacc.h)
const ROLE: Record<number, NodeRole> = {
  12: 'menuitem', // MENUITEM
  15: 'document', // DOCUMENT
  30: 'link', // LINK
  34: 'listitem', // LISTITEM
  36: 'treeitem', // OUTLINEITEM
  37: 'tab', // PAGETAB
  40: 'img', // GRAPHIC
  41: 'text', // STATICTEXT
  42: 'textbox', // TEXT (editable)
  43: 'button', // PUSHBUTTON
  44: 'checkbox', // CHECKBUTTON
  45: 'radio', // RADIOBUTTON
  46: 'combobox', // COMBOBOX
  51: 'slider', // SLIDER
  52: 'textbox', // SPINBUTTON (numeric input in Chromium)
  57: 'button', // BUTTONMENU
  62: 'button', // SPLITBUTTON
};
const TITLEBAR = 1;
const MENUBAR = 2;

// MSAA states
const STATE = {
  UNAVAILABLE: 0x1,
  SELECTED: 0x2,
  CHECKED: 0x10,
  READONLY: 0x40,
  INVISIBLE: 0x8000,
  OFFSCREEN: 0x10000,
  PROTECTED: 0x20000000,
};

/** Chromium's placeholder name for images without alt text: not a real name. */
const NO_ALT = /^要获取缺失的图片说明|^To get missing image descriptions/;

export function mapRole(msaaRole: number): NodeRole {
  return ROLE[msaaRole] ?? 'other';
}

export function mapNodes(nodes: MsaaNode[]): NativeNodeWithStates[] {
  const chromeRoots: string[] = [];
  return nodes.map((n) => {
    if (n.role === TITLEBAR || n.role === MENUBAR) chromeRoots.push(n.ref);
    const chrome = chromeRoots.some((r) => n.ref === r || n.ref.startsWith(r + '.'));
    const role = mapRole(n.role);
    return {
      ref: n.ref,
      depth: n.depth,
      role,
      name: role === 'img' && NO_ALT.test(n.name) ? '' : n.name,
      value: n.value,
      states: {
        invisible: (n.state & STATE.INVISIBLE) !== 0,
        offscreen: (n.state & STATE.OFFSCREEN) !== 0,
        disabled: (n.state & STATE.UNAVAILABLE) !== 0,
        checked: (n.state & STATE.CHECKED) !== 0,
        selected: (n.state & STATE.SELECTED) !== 0,
        // Mini-program picker fields report UNAVAILABLE and/or READONLY: typing into them does nothing.
        readonly: role === 'textbox' && (n.state & (STATE.READONLY | STATE.UNAVAILABLE)) !== 0,
        protected: (n.state & STATE.PROTECTED) !== 0,
        chrome,
      },
    };
  });
}

export function mapWindow(w: MsaaWindow): WindowInfo {
  return {
    id: String(w.hwnd),
    title: w.title,
    app: w.exe,
    pid: w.pid,
    minimized: w.minimized,
    ...(w.exePath ? { exePath: w.exePath } : {}),
    ...(w.elevated ? { elevated: true } : {}),
  };
}
