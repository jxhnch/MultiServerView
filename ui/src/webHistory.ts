/**
 * Back and forward for a page shown in a frame. The history of the web view is shared by all frames of the window, so going back
 * there could move another tab. Each web tab therefore keeps its own list of addresses.
 */
export interface WebHistory {
  /** null = a page whose address is not known (it was not delivered by the proxy). */
  entries: (string | null)[];
  index: number;
  /** The app opened the current entry itself and its page has not reported yet. */
  pending: boolean;
  /** history.length of the last report: it stays the same when a page replaces itself. */
  length: number;
}

/** From this length on browsers may drop old entries instead of counting up. */
const FULL = 50;

export const startHistory = (address: string): WebHistory => ({ entries: [address], index: 0, pending: true, length: 0 });

const push = (h: WebHistory, address: string | null, pending: boolean, length: number): WebHistory => ({
  entries: [...h.entries.slice(0, h.index + 1), address],
  index: h.index + 1,
  pending,
  length,
});

const replace = (h: WebHistory, address: string, length: number): WebHistory => ({
  entries: h.entries.map((e, i) => (i === h.index ? address : e)),
  index: h.index,
  pending: false,
  length,
});

/** An address that the app opens: typed or the start page. */
export const visit = (h: WebHistory, address: string): WebHistory =>
  h.entries[h.index] === address ? { ...h, pending: true } : push(h, address, true, h.length);

const known = (h: WebHistory, index: number) => (h.entries[index] ?? null) !== null;

export const canGo = (h: WebHistory, step: -1 | 1): boolean => known(h, h.index + step);

export const move = (h: WebHistory, step: -1 | 1): WebHistory => (canGo(h, step) ? { ...h, index: h.index + step, pending: true } : h);

/** The page in the frame says where it is. "load": a new document, not a change within the page. */
export function report(h: WebHistory, address: string, length: number, load: boolean): WebHistory {
  if (h.pending) return load ? replace(h, address, length) : h;
  if (h.entries[h.index] === address) return { ...h, length };
  if (length !== h.length || length >= FULL) return push(h, address, false, length);
  if (h.entries[h.index - 1] === address) return { ...h, index: h.index - 1 };
  if (h.entries[h.index + 1] === address) return { ...h, index: h.index + 1 };
  return replace(h, address, length);
}

/** Something was loaded that does not report, such as a picture or a page of another site. */
export const reportUnknown = (h: WebHistory): WebHistory =>
  h.pending ? { ...h, pending: false } : h.entries[h.index] === null ? h : push(h, null, false, h.length);
