import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useRef, useState, type FormEvent } from 'react'
import { ApiError, uploadDocument, type UploadResponse } from '../documents'

const knownTickers = ['CRCL', 'NBIS', 'IREN', 'BE']
const markdownPattern = /\.(md|markdown)$/i

export function UploadForm() {
  const queryClient = useQueryClient()
  const formRef = useRef<HTMLFormElement>(null)
  const [file, setFile] = useState<File | null>(null)
  const [clientErrors, setClientErrors] = useState<Record<string, string[]>>({})
  const [result, setResult] = useState<UploadResponse | null>(null)

  const mutation = useMutation({
    mutationFn: uploadDocument,
    onSuccess: (response) => {
      setResult(response)
      setFile(null)
      formRef.current?.reset()
      void queryClient.invalidateQueries({ queryKey: ['documents'] })
    },
  })

  const serverErrors = mutation.error instanceof ApiError ? mutation.error.fieldErrors : {}
  const errors = { ...serverErrors, ...clientErrors }

  function onSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setResult(null)
    mutation.reset()

    const data = new FormData(event.currentTarget)
    const text = (name: string) => String(data.get(name) ?? '')
    const problems: Record<string, string[]> = {}
    if (!file) problems.file = ['Choose a Markdown (.md) file.']
    else if (!markdownPattern.test(file.name)) problems.file = ['Only .md or .markdown files are supported.']
    if (!text('ticker').trim()) problems.ticker = ['Ticker is required.']
    setClientErrors(problems)
    if (Object.keys(problems).length > 0 || !file) return

    mutation.mutate({
      file,
      ticker: text('ticker'),
      companyName: text('companyName'),
      title: text('title'),
      filingType: text('filingType'),
      fiscalYear: text('fiscalYear'),
      periodEnd: text('periodEnd'),
      sourceUrl: text('sourceUrl'),
    })
  }

  const fieldError = (name: string) =>
    errors[name]?.length ? (
      <span id={`${name}-error`} role="alert" className="field-error">
        {errors[name].join(' ')}
      </span>
    ) : null
  const describedBy = (name: string) => (errors[name]?.length ? `${name}-error` : undefined)

  return (
    <form ref={formRef} onSubmit={onSubmit} className="upload-form" noValidate>
      <h2>Upload a Markdown document</h2>
      <label>
        Markdown file (.md)
        <input
          type="file"
          name="file"
          accept=".md,.markdown,text/markdown"
          onChange={(e) => setFile(e.target.files?.[0] ?? null)}
          aria-describedby={describedBy('file')}
        />
        {fieldError('file')}
      </label>
      <label>
        Ticker
        <input name="ticker" list="known-tickers" maxLength={16} aria-describedby={describedBy('ticker')} />
        <datalist id="known-tickers">
          {knownTickers.map((t) => (
            <option key={t} value={t} />
          ))}
        </datalist>
        {fieldError('ticker')}
      </label>
      <label>
        Company name <span className="muted">(only for a new ticker)</span>
        <input name="companyName" maxLength={200} aria-describedby={describedBy('companyName')} />
        {fieldError('companyName')}
      </label>
      <label>
        Title <span className="muted">(defaults to the file name)</span>
        <input name="title" maxLength={300} aria-describedby={describedBy('title')} />
        {fieldError('title')}
      </label>
      <label>
        Filing type
        <select name="filingType" defaultValue="OTHER">
          <option value="10-K">10-K</option>
          <option value="10-Q">10-Q</option>
          <option value="OTHER">Other</option>
        </select>
        {fieldError('filingType')}
      </label>
      <label>
        Fiscal year
        <input name="fiscalYear" inputMode="numeric" pattern="[0-9]{4}" aria-describedby={describedBy('fiscalYear')} />
        {fieldError('fiscalYear')}
      </label>
      <label>
        Period end
        <input name="periodEnd" type="date" aria-describedby={describedBy('periodEnd')} />
        {fieldError('periodEnd')}
      </label>
      <label>
        Source URL <span className="muted">(provenance only)</span>
        <input name="sourceUrl" type="url" aria-describedby={describedBy('sourceUrl')} />
        {fieldError('sourceUrl')}
      </label>

      <button type="submit" disabled={mutation.isPending}>
        {mutation.isPending ? 'Uploading…' : 'Upload and index'}
      </button>

      {mutation.isError && (
        <p role="alert" className="status status-bad">
          {mutation.error.message}
        </p>
      )}
      {result && (
        <p role="status" className="status status-ok">
          {result.duplicate
            ? 'This exact file was already uploaded; nothing new was created.'
            : 'Uploaded. Indexing has started.'}
        </p>
      )}
    </form>
  )
}
