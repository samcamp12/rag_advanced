import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { DocumentSummary } from '../documents'
import { DocumentsPage } from './DocumentsPage'

const emptyList = { items: [], page: 1, pageSize: 100, totalCount: 0 }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

function doc(overrides: Partial<DocumentSummary['currentVersion'] & object>): DocumentSummary {
  return {
    documentId: 'd1',
    title: 'Aurora notes',
    ticker: 'CRCL',
    companyName: 'Circle',
    filingType: '10-K',
    fiscalYear: 2025,
    periodEnd: null,
    sourceUrl: null,
    createdAt: '2026-01-01T00:00:00Z',
    currentVersion: {
      versionId: 'v1',
      versionNumber: 1,
      filename: 'aurora.md',
      status: 'ready',
      uploadedAt: '2026-01-01T00:00:00Z',
      chunkCount: 3,
      latestJob: null,
      ...overrides,
    },
  }
}

function renderPage() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(
    <QueryClientProvider client={client}>
      <DocumentsPage />
    </QueryClientProvider>,
  )
}

afterEach(() => vi.unstubAllGlobals())

describe('DocumentsPage', () => {
  it('shows an empty state', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(json(emptyList)))
    renderPage()

    expect(await screen.findByText(/No documents yet/)).toBeInTheDocument()
  })

  it('lists documents with status and chunk count', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(json({ ...emptyList, items: [doc({})], totalCount: 1 })))
    renderPage()

    expect(await screen.findByText('Aurora notes')).toBeInTheDocument()
    expect(screen.getByText('ready')).toBeInTheDocument()
    expect(screen.getByText('3')).toBeInTheDocument()
  })

  it('shows the failure reason and retries the failed job', async () => {
    const failed = doc({
      status: 'failed',
      chunkCount: 0,
      latestJob: {
        jobId: 'j1', documentVersionId: 'v1', status: 'failed', stage: 'embedding', attempts: 1,
        createdAt: '', startedAt: null, completedAt: null, lastError: 'OpenAI API key is not configured.',
      },
    })
    const fetchMock = vi.fn().    mockImplementation((_url: string, init?: RequestInit) =>
      Promise.resolve(init?.method === 'POST' ? json({}, 202) : json({ ...emptyList, items: [failed], totalCount: 1 })))
    vi.stubGlobal('fetch', fetchMock)
    renderPage()

    expect(await screen.findByText('OpenAI API key is not configured.')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Retry' }))

    await waitFor(() => expect(fetchMock).toHaveBeenCalledWith('/api/ingestion-jobs/j1/retry', { method: 'POST' }))
  })

  it('rejects non-Markdown files and missing ticker without calling the API', async () => {
    const fetchMock = vi.fn().mockResolvedValue(json(emptyList))
    vi.stubGlobal('fetch', fetchMock)
    renderPage()
    await screen.findByText(/No documents yet/)

    await userEvent.upload(screen.getByLabelText(/Markdown file/), new File(['x'], 'report.pdf', { type: 'application/pdf' }), {
      applyAccept: false,
    })
    await userEvent.click(screen.getByRole('button', { name: 'Upload and index' }))

    expect(await screen.findByText('Only .md or .markdown files are supported.')).toBeInTheDocument()
    expect(screen.getByText('Ticker is required.')).toBeInTheDocument()
    expect(fetchMock.mock.calls.every(([, init]) => init?.method !== 'POST')).toBe(true)
  })

  it('uploads a Markdown file with its metadata and confirms', async () => {
    const fetchMock = vi.fn().mockImplementation((_url: string, init?: RequestInit) =>
      Promise.resolve(init?.method === 'POST' ? json({ documentId: 'd', versionId: 'v', jobId: 'j' }, 202) : json(emptyList)))
    vi.stubGlobal('fetch', fetchMock)
    renderPage()
    await screen.findByText(/No documents yet/)

    await userEvent.upload(screen.getByLabelText(/Markdown file/), new File(['# Hi'], 'notes.md', { type: 'text/markdown' }))
    await userEvent.type(screen.getByLabelText(/^Ticker/), 'crcl')
    await userEvent.type(screen.getByLabelText(/Fiscal year/), '2025')
    await userEvent.click(screen.getByRole('button', { name: 'Upload and index' }))

    expect(await screen.findByText('Uploaded. Indexing has started.')).toBeInTheDocument()
    const post = fetchMock.mock.calls.find(([, init]) => init?.method === 'POST')!
    const body = post[1].body as FormData
    expect((body.get('file') as File).name).toBe('notes.md')
    expect(body.get('ticker')).toBe('crcl')
    expect(body.get('fiscalYear')).toBe('2025')
    expect(body.has('title')).toBe(false)
  })

  it('shows server-side field errors', async () => {
    const fetchMock = vi.fn().mockImplementation((_url: string, init?: RequestInit) =>
      Promise.resolve(
        init?.method === 'POST' ? json({ errors: { companyName: ['Unknown ticker ZZZ; provide companyName to add it.'] } }, 400) : json(emptyList),
      ))
    vi.stubGlobal('fetch', fetchMock)
    renderPage()
    await screen.findByText(/No documents yet/)

    await userEvent.upload(screen.getByLabelText(/Markdown file/), new File(['# Hi'], 'notes.md'))
    await userEvent.type(screen.getByLabelText(/^Ticker/), 'ZZZ')
    await userEvent.click(screen.getByRole('button', { name: 'Upload and index' }))

    expect(await screen.findByText(/Unknown ticker ZZZ/)).toBeInTheDocument()
  })

  it('tells the user when the same file was already uploaded', async () => {
    const fetchMock = vi.fn().mockImplementation((_url: string, init?: RequestInit) =>
      Promise.resolve(init?.method === 'POST' ? json({ documentId: 'd', versionId: 'v', jobId: 'j', duplicate: true }) : json(emptyList)))
    vi.stubGlobal('fetch', fetchMock)
    renderPage()
    await screen.findByText(/No documents yet/)

    await userEvent.upload(screen.getByLabelText(/Markdown file/), new File(['# Hi'], 'notes.md'))
    await userEvent.type(screen.getByLabelText(/^Ticker/), 'BE')
    await userEvent.click(screen.getByRole('button', { name: 'Upload and index' }))

    expect(await screen.findByText(/already uploaded/)).toBeInTheDocument()
  })
})
