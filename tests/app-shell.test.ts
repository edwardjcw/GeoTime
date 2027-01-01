// @vitest-environment jsdom
import { afterEach, beforeEach, describe, it, expect, vi } from 'vitest';
import { AppShell } from '../src/ui/app-shell';

describe('AppShell', () => {
  let root: HTMLElement;
  let shell: AppShell;

  beforeEach(() => {
    vi.useFakeTimers();
    root = document.createElement('div');
    document.body.appendChild(root);
    shell = new AppShell(root);
  });
  afterEach(() => {
    shell.dispose();
    root.remove();
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  const button = (text: string) =>
    [...root.querySelectorAll('button')].find((b) => b.textContent!.includes(text))!;
  const parentWith = (el: HTMLElement, test: (e: HTMLElement) => boolean): HTMLElement => {
    let e = el;
    while (!test(e)) e = e.parentElement!;
    return e;
  };

  it('keeps the sidebar above the timeline and the cross-section panel', () => {
    const sidebar = parentWith(button('New Planet'), (e) => e.style.width === '260px');
    const panel = parentWith(button('Export PNG'), (e) => e.style.position === 'absolute');
    const timeline = [...root.children].find(
      (e) => (e as HTMLElement).style.height === '40px') as HTMLElement;

    expect(timeline.style.bottom).toBe('0px');
    expect(sidebar.style.bottom).toBe('40px');

    shell.showCrossSection();
    const panelHeight = parseInt(panel.style.height, 10);
    expect(parseInt(timeline.style.bottom, 10)).toBe(panelHeight);
    expect(parseInt(sidebar.style.bottom, 10)).toBe(panelHeight + 40);

    shell.hideCrossSection();
    expect(sidebar.style.bottom).toBe('40px');
  });

  it('never keeps more than one outside-click listener for the description modal', () => {
    const live = new Set<unknown>();
    const add = document.addEventListener.bind(document);
    const remove = document.removeEventListener.bind(document);
    vi.spyOn(document, 'addEventListener').mockImplementation((type: string, fn: EventListenerOrEventListenerObject) => {
      if (type === 'click') live.add(fn);
      add(type, fn);
    });
    vi.spyOn(document, 'removeEventListener').mockImplementation((type: string, fn: EventListenerOrEventListenerObject) => {
      live.delete(fn);
      remove(type, fn);
    });
    const onClose = vi.fn();
    shell.onDescribeClose(onClose);

    for (let i = 0; i < 3; i++) {
      shell.showDescriptionModal();
      vi.advanceTimersByTime(200);
    }
    expect(live.size).toBe(1);

    document.body.click();
    expect(onClose).toHaveBeenCalledTimes(1);
    expect(live.size).toBe(0);

    // Closed before the listener was attached
    shell.showDescriptionModal();
    shell.hideDescriptionModal();
    vi.advanceTimersByTime(200);
    expect(live.size).toBe(0);
  });

  it('keeps the selected event layer when the type list is refreshed', () => {
    const select = root.querySelector('select')!;
    shell.setEventLayerTypes(['VolcanicAsh', 'ImpactEjecta']);
    select.value = 'ImpactEjecta';
    shell.setEventLayerTypes(['VolcanicAsh', 'ImpactEjecta']);
    expect(select.value).toBe('ImpactEjecta');
    shell.setEventLayerTypes(['VolcanicAsh', 'ImpactEjecta', 'GammaRayBurst']);
    expect(select.value).toBe('ImpactEjecta');
  });

  it('shows the tectonic agent as running while any of its sub-phases is', () => {
    const status = () => [...root.querySelectorAll('span')]
      .find((s) => s.textContent === '⛰ Tectonic')!.nextElementSibling!.textContent;
    shell.updateAgentStatuses({ 'tectonic:advection': 'done', 'tectonic:collision': 'running' });
    expect(status()).toContain('running');
    shell.updateAgentStatuses({ 'tectonic:advection': 'done', 'tectonic:collision': 'done' });
    expect(status()).toContain('done');
  });
});
