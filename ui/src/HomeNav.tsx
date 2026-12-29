import type { Section, Theme } from './appState';
import { IconClock, IconCloud, IconCode, IconForward, IconKey, IconMoon, IconServer, IconSettings, IconShield, IconSparkle, IconSun, IconUpload } from './Icons';

interface Props {
  section: Section;
  goTo: (s: Section) => void;
  mcpRunning: boolean;
  theme: Theme;
  toggleTheme: () => void;
}

export function HomeNav({ section, goTo, mcpRunning, theme, toggleTheme }: Props) {
  return (
    <nav className="nav">
      <button className={'nav-item' + (section === 'hosts' ? ' on' : '')} onClick={() => goTo('hosts')}>
        <IconServer size={17} /> Hosts
      </button>
      <button className={'nav-item' + (section === 'keys' ? ' on' : '')} onClick={() => goTo('keys')}>
        <IconKey size={17} /> Keys
      </button>
      <button className={'nav-item' + (section === 'snippets' ? ' on' : '')} onClick={() => goTo('snippets')}>
        <IconCode size={17} /> Snippets
      </button>
      <button className={'nav-item' + (section === 'forwards' ? ' on' : '')} onClick={() => goTo('forwards')}>
        <IconForward size={17} /> Port Forwarding
      </button>
      <button className={'nav-item' + (section === 'knownhosts' ? ' on' : '')} onClick={() => goTo('knownhosts')}>
        <IconShield size={17} /> Known Hosts
      </button>
      <button className={'nav-item' + (section === 'logs' ? ' on' : '')} onClick={() => goTo('logs')}>
        <IconClock size={17} /> Logs
      </button>
      <button className={'nav-item' + (section === 'import' ? ' on' : '')} onClick={() => goTo('import')}>
        <IconUpload size={17} /> Import
      </button>
      <button className={'nav-item' + (section === 'cloud' ? ' on' : '')} onClick={() => goTo('cloud')}>
        <IconCloud size={17} /> Vault source
      </button>
      <button className={'nav-item' + (section === 'mcp' ? ' on' : '')} onClick={() => goTo('mcp')}>
        <IconSparkle size={17} /> AI tools
        {mcpRunning && (
          <span
            title="MCP server running"
            style={{ width: 7, height: 7, borderRadius: '50%', background: 'var(--ok)', marginLeft: 'auto', flexShrink: 0 }}
          />
        )}
      </button>
      <div className="nav-foot">
        <button className={'nav-item grow' + (section === 'settings' ? ' on' : '')} onClick={() => goTo('settings')}>
          <IconSettings size={17} /> Settings
        </button>
        <button className="ghost" title={theme === 'light' ? 'Dark theme' : 'Light theme'} onClick={toggleTheme}>
          {theme === 'light' ? <IconMoon size={16} /> : <IconSun size={16} />}
        </button>
      </div>
    </nav>
  );
}
