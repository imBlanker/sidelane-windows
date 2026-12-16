import { describe, expect, it } from 'vitest';
import { mapNodes, mapRole, mapWindow, type MsaaNode } from '../src/map.js';

const n = (ref: string, role: number, name = '', state = 0, value = ''): MsaaNode => ({
  ref, depth: ref ? ref.split('.').length : 0, role, state, name, value, defaultAction: '', rect: [0, 0, 1, 1],
});

describe('MSAA mapping', () => {
  it('maps roles', () => {
    expect(mapRole(41)).toBe('text');
    expect(mapRole(42)).toBe('textbox');
    expect(mapRole(52)).toBe('textbox'); // Chromium numeric input
    expect(mapRole(43)).toBe('button');
    expect(mapRole(15)).toBe('document');
    expect(mapRole(20)).toBe('other');
  });

  it('maps states, picker fields and window chrome', () => {
    const out = mapNodes([
      n('', 16, '粤就业'),
      n('0', 1, '粤就业'), // TITLEBAR
      n('0.0', 43, '关闭'), // inside the title bar: chrome
      n('1', 15, '编辑简历'),
      n('1.0', 42, '', 0x1), // UNAVAILABLE picker field
      n('1.1', 52, '', 0, '15000'),
      n('1.2', 42, '', 0x20000000), // PROTECTED
      n('1.3', 41, 'x', 0x8000), // INVISIBLE
      n('1.4', 40, '要获取缺失的图片说明，请打开上下文菜单。'),
    ]);
    expect(out[2].states.chrome).toBe(true);
    expect(out[3].states.chrome).toBe(false);
    expect(out[4]).toMatchObject({ role: 'textbox', states: { readonly: true, disabled: true } });
    expect(out[5]).toMatchObject({ role: 'textbox', value: '15000', states: { readonly: false } });
    expect(out[6].states.protected).toBe(true);
    expect(out[7].states.invisible).toBe(true);
    expect(out[8].name).toBe('');
  });

  it('maps windows to string ids', () => {
    expect(mapWindow({ hwnd: 330566, title: '粤就业', className: 'Chrome_WidgetWin_0', pid: 1, exe: 'WeChatAppEx.exe', minimized: false, rect: [] }))
      .toEqual({ id: '330566', title: '粤就业', app: 'WeChatAppEx.exe', pid: 1, minimized: false });
  });
});
