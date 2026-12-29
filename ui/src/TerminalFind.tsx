import { useEffect, useRef, useState } from 'react';
import type { SearchAddon } from '@xterm/addon-search';
import type { Terminal } from '@xterm/xterm';
import { IconClose } from './Icons';
import type { TermTheme } from './terminalThemes';

const DARK = { matchBackground: '#5c4a00', matchOverviewRuler: '#b58900', activeMatchBackground: '#b35c00', activeMatchBorder: '#ff9d3c', activeMatchColorOverviewRuler: '#ff9d3c' };
const LIGHT = { matchBackground: '#ffe58a', matchOverviewRuler: '#d9a400', activeMatchBackground: '#ffb347', activeMatchBorder: '#e07b00', activeMatchColorOverviewRuler: '#e07b00' };

/** Search in the output of a terminal. It starts at the bottom: Enter goes to older matches, Shift+Enter to newer ones. */
export function TerminalFind({ term, search, theme, focusKey, onClose }: { term: Terminal; search: SearchAddon; theme: TermTheme; focusKey: number; onClose: () => void }) {
  const input = useRef<HTMLInputElement>(null);
  const [text, setText] = useState('');
  const [caseSensitive, setCaseSensitive] = useState(false);
  const [result, setResult] = useState<{ index: number; count: number }>({ index: -1, count: 0 });
  const options = { caseSensitive, decorations: parseInt(theme.bg.slice(1, 3), 16) > 128 ? LIGHT : DARK };

  useEffect(() => {
    input.current?.focus();
    input.current?.select();
  }, [focusKey]);

  useEffect(() => {
    const off = search.onDidChangeResults((r) => setResult({ index: r.resultIndex, count: r.resultCount }));
    return () => {
      off.dispose();
      search.clearDecorations();
      term.clearSelection();
    };
  }, [search, term]);

  useEffect(() => {
    term.clearSelection();
    if (text) search.findPrevious(text, options);
    else {
      search.clearDecorations();
      setResult({ index: -1, count: 0 });
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [text, caseSensitive, theme]);

  const older = () => text && search.findPrevious(text, options);
  const newer = () => text && search.findNext(text, options);

  return (
    <div
      className="term-find"
      role="search"
      onKeyDown={(e) => {
        if (e.key === 'Escape') {
          e.preventDefault();
          onClose();
        } else if (e.key === 'Enter' && e.target === input.current) {
          e.preventDefault();
          if (e.shiftKey) newer();
          else older();
        }
      }}
    >
      <input ref={input} value={text} spellCheck={false} aria-label="Find in the terminal" placeholder="Find in the terminal" onChange={(e) => setText(e.target.value)} />
      <span className={'term-find-count' + (text && result.count === 0 ? ' none' : '')} aria-live="polite">
        {!text ? '' : result.count === 0 ? 'No match' : result.index < 0 ? `${result.count}+` : `${result.index + 1} of ${result.count}`}
      </span>
      <button className={caseSensitive ? 'on' : ''} aria-pressed={caseSensitive} title="Match upper and lower case" onClick={() => setCaseSensitive((v) => !v)}>
        Aa
      </button>
      <button title="Older match (Enter)" aria-label="Older match" disabled={result.count === 0} onClick={older}>
        ↑
      </button>
      <button title="Newer match (Shift+Enter)" aria-label="Newer match" disabled={result.count === 0} onClick={newer}>
        ↓
      </button>
      <button title="Close (Esc)" aria-label="Close the search" onClick={onClose}>
        <IconClose size={13} />
      </button>
    </div>
  );
}
