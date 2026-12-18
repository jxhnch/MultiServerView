export const isMac = typeof navigator !== 'undefined' && /Mac/i.test(navigator.platform || '') && !/iPhone|iPad|iPod/i.test(navigator.userAgent || '');
