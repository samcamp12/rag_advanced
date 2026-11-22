import { NavLink, Navigate, Route, Routes } from 'react-router-dom'
import { DocumentsPage } from './pages/DocumentsPage'
import { NotImplemented } from './pages/NotImplemented'
import { SettingsPage } from './pages/SettingsPage'
import { ChatPage } from './pages/ChatPage'
import { RetrievalDebuggerPage } from './pages/RetrievalDebuggerPage'

const pages = [
  {
    path: 'chat',
    label: 'Chat',
    milestone: 'M2',
    description: 'Ask questions answered from your indexed filings with page citations.',
  },
  {
    path: 'retrieval-debugger',
    label: 'Retrieval Debugger',
    milestone: 'M2/M4',
    description: 'Inspect ranked chunks, scores and timings for a query.',
  },
  {
    path: 'experiment-lab',
    label: 'Experiment Lab',
    milestone: 'M3',
    description: 'Compare RAG configurations on a golden dataset.',
  },
  {
    path: 'agent-traces',
    label: 'Agent Traces',
    milestone: 'M5',
    description: 'Review tool calls made by agent runs.',
  },
] as const

export default function App() {
  return (
    <div className="layout">
      <header>
        <span className="brand">Financial Research Copilot</span>
        <nav aria-label="Main">
          <NavLink to="/documents">Documents</NavLink>
          {pages.map((p) => (
            <NavLink key={p.path} to={`/${p.path}`}>
              {p.label}
            </NavLink>
          ))}
          <NavLink to="/settings">Settings</NavLink>
        </nav>
      </header>
      <main>
        <Routes>
          <Route path="/" element={<Navigate to="/documents" replace />} />
          <Route path="/documents" element={<DocumentsPage />} />
          {pages.map((p) => (
            <Route
              key={p.path}
              path={`/${p.path}`}
              element={p.path === 'chat' ? <ChatPage /> : p.path === 'retrieval-debugger' ? <RetrievalDebuggerPage /> : <NotImplemented title={p.label} milestone={p.milestone} description={p.description} />}
            />
          ))}
          <Route path="/settings" element={<SettingsPage />} />
          <Route path="*" element={<p>Page not found.</p>} />
        </Routes>
      </main>
    </div>
  )
}
