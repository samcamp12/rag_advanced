import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { DocumentSummary, MetadataIssue } from '../documents'
import { DocumentsPage } from './DocumentsPage'

const emptyList = { items: [], page: 1, pageSize: 100, totalCount: 0 }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

function doc(overrides: Partial<DocumentSummary['currentVersion'] & object>, extra: Partial<DocumentSummary> = {}): DocumentSummary {
  return {
    documentId: 'd1',
    title: 'Aurora notes',
    ticker: 'CRCL',
    companyName: 'Circle',
    filingType: '10-K',
    fiscalYear: 2025,
    fiscalQuarter: null,
    filingDate: '2026-02-20',
    periodEnd: '2025-12-31',
    accessionNumber: null,
    tickerAsFiled: null,
    companyNameAsFiled: null,
    sourceUrl: null,
    createdAt: '2026-01-01T00:00:00Z',
    metadata: { sources: {}, issues: [], proposedTicker: null, proposedCompanyName: null, confirmedAt: null },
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
    ...extra,
  }
}

function renderPage() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const view = render(
    <QueryClientProvider client={client}>
      <DocumentsPage />
    </QueryClientProvider>,
  )
  return { ...view, client }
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

  it('shows preserved versions and uploads a replacement to the version endpoint', async () => {
    const document = doc({})
    const fetchMock = vi.fn().mockImplementation((url: string, init?: RequestInit) => {
      if (init?.method === 'POST') return Promise.resolve(json({ documentId: 'd1', versionId: 'v2', jobId: 'j2' }, 202))
      if (url === '/api/documents/d1') return Promise.resolve(json({ summary: document, versions: [
        document.currentVersion, { ...document.currentVersion, versionId: 'v0', versionNumber: 0, filename: 'older.md', isCurrent: false },
      ] }))
      return Promise.resolve(json({ ...emptyList, items: [document], totalCount: 1 }))
    })
    vi.stubGlobal('fetch', fetchMock)
    renderPage()
    await userEvent.click(await screen.findByRole('button', { name: 'Replace file / versions' }))
    expect(await screen.findByRole('link', { name: 'older.md' })).toHaveAttribute('href', '/api/documents/d1/file?versionId=v0')
    const file = new File(['# Updated budget'], 'new.md', { type: 'text/markdown' })
    await userEvent.upload(screen.getByLabelText('Replacement Markdown file'), file)
    await userEvent.click(screen.getByRole('button', { name: 'Replace and index' }))
    expect(await screen.findByText(/previous versions are preserved/)).toBeInTheDocument()
    const upload = fetchMock.mock.calls.find(([, init]) => init?.method === 'POST')!
    expect(upload[0]).toBe('/api/documents/d1/versions')
    expect((upload[1].body as FormData).get('file')).toBe(file)
    expect(screen.getByLabelText('Replacement Markdown file')).toHaveValue('')
  })

  it.each(['pending', 'indexing', 'needs_review'] as const)(
    'allows choosing a replacement while %s and submits it once ready', async (status) => {
      let document = doc({ status })
      const fetchMock = vi.fn().mockImplementation((url: string, init?: RequestInit) => {
        if (init?.method === 'POST') return Promise.resolve(json({ documentId: 'd1', versionId: 'v2', jobId: 'j2' }, 202))
        if (url === '/api/documents/d1') return Promise.resolve(json({ summary: document, versions: [document.currentVersion] }))
        return Promise.resolve(json({ ...emptyList, items: [document], totalCount: 1 }))
      })
      vi.stubGlobal('fetch', fetchMock)
      const { client } = renderPage()
      await userEvent.click(await screen.findByRole('button', { name: 'Replace file / versions' }))

      const input = screen.getByLabelText('Replacement Markdown file')
      expect(input).toBeEnabled()
      const file = new File(['# Updated budget'], 'new.md', { type: 'text/markdown' })
      await userEvent.upload(input, file)
      expect((input as HTMLInputElement).files?.[0]).toBe(file)
      const submit = screen.getByRole('button', { name: 'Replace and index' })
      expect(submit).toBeDisabled()
      expect(submit).toHaveAccessibleDescription(status === 'needs_review'
        ? /Complete metadata review using the Review action/
        : /Wait for indexing to finish/)
      await userEvent.click(submit)
      expect(fetchMock.mock.calls.every(([, init]) => init?.method !== 'POST')).toBe(true)

      document = doc({ status: 'ready' })
      await client.invalidateQueries({ queryKey: ['documents'] })
      await waitFor(() => expect(submit).toBeEnabled())
      await userEvent.click(submit)

      expect(await screen.findByText(/previous versions are preserved/)).toBeInTheDocument()
      const upload = fetchMock.mock.calls.find(([, init]) => init?.method === 'POST')!
      expect(upload[0]).toBe('/api/documents/d1/versions')
      expect((upload[1].body as FormData).get('file')).toBe(file)
    },
  )

  it('confirms removal, sends DELETE for the selected document, and refreshes the library', async () => {
    const other = doc({}, { documentId: 'd2', title: 'Other filing' })
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(json({ ...emptyList, items: [doc({}), other], totalCount: 2 }))
      .mockResolvedValueOnce(new Response(null, { status: 204 }))
      .mockResolvedValueOnce(json({ ...emptyList, items: [other], totalCount: 1 }))
    const confirm = vi.fn().mockReturnValue(true)
    vi.stubGlobal('fetch', fetchMock)
    vi.stubGlobal('confirm', confirm)
    renderPage()

    const row = (await screen.findByText('Aurora notes')).closest('tr')!
    await userEvent.click(within(row).getByRole('button', { name: 'Remove' }))

    expect(confirm).toHaveBeenCalledWith(expect.stringContaining('Aurora notes'))
    expect(fetchMock).toHaveBeenCalledWith('/api/documents/d1', { method: 'DELETE' })
    await waitFor(() => expect(screen.queryByText('Aurora notes')).not.toBeInTheDocument())
    expect(screen.getByText('Other filing')).toBeInTheDocument()
  })

  it('keeps the file when removal is cancelled', async () => {
    const fetchMock = vi.fn().mockResolvedValue(json({ ...emptyList, items: [doc({})], totalCount: 1 }))
    vi.stubGlobal('fetch', fetchMock)
    vi.stubGlobal('confirm', vi.fn().mockReturnValue(false))
    renderPage()

    await userEvent.click(await screen.findByRole('button', { name: 'Remove' }))

    expect(fetchMock).toHaveBeenCalledTimes(1)
    expect(screen.getByText('Aurora notes')).toBeInTheDocument()
  })

  it('shows removal progress and preserves the row with an error if deletion fails', async () => {
    let finishDelete!: (response: Response) => void
    const fetchMock = vi.fn().mockImplementation((_url: string, init?: RequestInit) =>
      init?.method === 'DELETE'
        ? new Promise<Response>((resolve) => { finishDelete = resolve })
        : Promise.resolve(json({ ...emptyList, items: [doc({})], totalCount: 1 })))
    vi.stubGlobal('fetch', fetchMock)
    vi.stubGlobal('confirm', vi.fn().mockReturnValue(true))
    renderPage()

    await userEvent.click(await screen.findByRole('button', { name: 'Remove' }))
    expect(await screen.findByRole('button', { name: 'Removing…' })).toBeDisabled()
    finishDelete(json({ detail: 'Wait for indexing to finish.' }, 409))

    expect(await screen.findByRole('alert')).toHaveTextContent('Could not remove document: Wait for indexing to finish.')
    expect(screen.getByText('Aurora notes')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Remove' })).toBeEnabled()
  })

  it.each(['pending', 'indexing'] as const)('disables removal while a document is %s', async (status) => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(json({ ...emptyList, items: [doc({ status })], totalCount: 1 })))
    renderPage()

    expect(await screen.findByRole('button', { name: 'Remove' })).toBeDisabled()
  })

  it('rejects non-Markdown files without calling the API', async () => {
    const fetchMock = vi.fn().mockResolvedValue(json(emptyList))
    vi.stubGlobal('fetch', fetchMock)
    renderPage()
    await screen.findByText(/No documents yet/)

    await userEvent.upload(screen.getByLabelText(/Markdown file/), new File(['x'], 'report.pdf', { type: 'application/pdf' }), {
      applyAccept: false,
    })
    await userEvent.click(screen.getByRole('button', { name: 'Upload and index' }))

    expect(await screen.findByText('Only .md or .markdown files are supported.')).toBeInTheDocument()
    expect(fetchMock.mock.calls.every(([, init]) => init?.method !== 'POST')).toBe(true)
  })

  it('uploads an EDGAR-named file with no metadata typed and lets the server detect it', async () => {
    const fetchMock = vi.fn().mockImplementation((_url: string, init?: RequestInit) =>
      Promise.resolve(init?.method === 'POST' ? json({ documentId: 'd', versionId: 'v', jobId: 'j' }, 202) : json(emptyList)))
    vi.stubGlobal('fetch', fetchMock)
    renderPage()
    await screen.findByText(/No documents yet/)

    await userEvent.upload(
      screen.getByLabelText(/Markdown file/),
      new File(['# Hi'], '20261105-10-Q-IREN Ltd-0001878848-26-000066.md', { type: 'text/markdown' }),
    )
    await userEvent.click(screen.getByRole('button', { name: 'Upload and index' }))

    expect(await screen.findByText('Uploaded. Indexing has started.')).toBeInTheDocument()
    const body = fetchMock.mock.calls.find(([, init]) => init?.method === 'POST')![1].body as FormData
    expect(body.has('ticker')).toBe(false)
    expect(body.has('filingType')).toBe(false)
  })

  it('explains a document that is waiting for review and does not claim indexing started', async () => {
    const issue: MetadataIssue = { field: 'ticker', code: 'ticker_mismatch', severity: 'blocking', message: 'You entered CRCL but the cover page lists IREN.' }
    const fetchMock = vi.fn().mockImplementation((_url: string, init?: RequestInit) =>
      Promise.resolve(
        init?.method === 'POST'
          ? json({ documentId: 'd', versionId: 'v', jobId: null, needsReview: true, issues: [issue] }, 202)
          : json(emptyList),
      ))
    vi.stubGlobal('fetch', fetchMock)
    renderPage()
    await screen.findByText(/No documents yet/)

    await userEvent.upload(screen.getByLabelText(/Markdown file/), new File(['# Hi'], 'notes.md'))
    await userEvent.type(screen.getByLabelText(/^Ticker/), 'CRCL')
    await userEvent.click(screen.getByRole('button', { name: 'Upload and index' }))

    expect(await screen.findByText(/not indexed/)).toBeInTheDocument()
    expect(screen.getByText(/the cover page lists IREN/)).toBeInTheDocument()
    expect(screen.queryByText('Uploaded. Indexing has started.')).not.toBeInTheDocument()
  })

  it('confirms a document in review with the corrected ticker', async () => {
    const issue: MetadataIssue = { field: 'ticker', code: 'ticker_mismatch', severity: 'blocking', message: 'You entered CRCL but the cover page lists IREN.' }
    const waiting = doc(
      { status: 'needs_review', chunkCount: 0 },
      {
        ticker: null,
        companyName: null,
        tickerAsFiled: 'IREN',
        metadata: { sources: {}, issues: [issue], proposedTicker: 'CRCL', proposedCompanyName: null, confirmedAt: null },
      },
    )
    const fetchMock = vi.fn().mockImplementation((_url: string, init?: RequestInit) =>
      Promise.resolve(init?.method === 'POST' ? json({ documentId: 'd1', versionId: 'v1', jobId: 'j' }, 202) : json({ ...emptyList, items: [waiting], totalCount: 1 })))
    vi.stubGlobal('fetch', fetchMock)
    renderPage()

    await userEvent.click(await screen.findByRole('button', { name: 'Review' }))
    const panel = within(screen.getByRole('form', { name: /Review Aurora notes/ }))
    const ticker = panel.getByLabelText(/^Ticker/)
    expect(ticker).toHaveValue('CRCL')
    await userEvent.clear(ticker)
    await userEvent.type(ticker, 'IREN')
    await userEvent.click(panel.getByRole('button', { name: 'Confirm and index' }))

    await waitFor(() => expect(fetchMock).toHaveBeenCalledWith('/api/documents/d1/confirm-metadata', expect.objectContaining({ method: 'POST' })))
    const call = fetchMock.mock.calls.find(([url]) => String(url).endsWith('/confirm-metadata'))!
    expect(JSON.parse(call[1].body as string)).toMatchObject({ ticker: 'IREN', filingType: '10-K', filingDate: '2026-02-20' })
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
