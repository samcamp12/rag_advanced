import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from './App'

function renderApp(path: string) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={[path]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  )
}

afterEach(() => vi.unstubAllGlobals())

describe('App shell', () => {
  it('redirects to Documents with the upload form', () => {
    vi.stubGlobal('fetch', vi.fn().mockReturnValue(new Promise(() => {})))
    renderApp('/')

    expect(screen.getByRole('heading', { name: 'Documents' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Upload and index' })).toBeInTheDocument()
  })

  it('labels unbuilt pages honestly', () => {
    renderApp('/experiment-lab')

    expect(screen.getByRole('heading', { name: 'Experiment Lab' })).toBeInTheDocument()
    expect(screen.getByText(/Not implemented yet — planned for M3/)).toBeInTheDocument()
  })

  it('shows all primary navigation entries', () => {
    vi.stubGlobal('fetch', vi.fn().mockReturnValue(new Promise(() => {})))
    renderApp('/')

    for (const name of ['Documents', 'Chat', 'Retrieval Debugger', 'Experiment Lab', 'Agent Traces', 'Settings']) {
      expect(screen.getByRole('link', { name })).toBeInTheDocument()
    }
  })

  it('shows per-check readiness details on Settings', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        new Response(
          JSON.stringify({
            ready: false,
            checks: [{ name: 'pgvector', healthy: false, detail: 'pgvector is not installed' }],
          }),
          { status: 503 },
        ),
      ),
    )
    renderApp('/settings')

    expect(await screen.findByText('System not ready')).toBeInTheDocument()
    expect(screen.getByText(/pgvector is not installed/)).toBeInTheDocument()
  })

  it('shows an error when the API is unreachable', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('network')))
    renderApp('/settings')

    expect(await screen.findByRole('alert')).toHaveTextContent('API unreachable')
  })
})
