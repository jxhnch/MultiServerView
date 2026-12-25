export const isMac = typeof navigator !== 'undefined' && /Mac/i.test(navigator.platform || '') && !/iPhone|iPad|iPod/i.test(navigator.userAgent || '');
const isWindows = typeof navigator !== 'undefined' && /Win/i.test(navigator.platform || '');

/** Names of things that are called differently on every system. */
export const FILE_MANAGER = isMac ? 'Finder' : isWindows ? 'Explorer' : 'the file manager';
export const TRASH = isMac ? 'Trash' : isWindows ? 'Recycle Bin' : 'trash';
export const THIS_PC = isMac ? 'This Mac' : 'This PC';
