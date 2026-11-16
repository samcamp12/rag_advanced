import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useState, type FormEvent } from 'react'
import { ApiError, confirmMetadata, type DocumentSummary } from '../documents'
import { IssueList } from './IssueList'

/** Lets a user resolve a document whose metadata conflicts; nothing is indexed until this is confirmed. */
export function ReviewPanel({ document, onDone }: { document: DocumentSummary; onDone: () => void }) {
  const queryClient = useQueryClient()
  const [fields, setFields] = useState({
    ticker: document.metadata.proposedTicker ?? document.ticker ?? document.tickerAsFiled ?? '',
    companyName: document.metadata.proposedCompanyName ?? document.companyName ?? '',
    filingType: document.filingType,
    filingDate: document.filingDate ?? '',
    periodEnd: document.periodEnd ?? '',
    fiscalYear: '',
  })

  const mutation = useMutation({
    mutationFn: () => confirmMetadata(document.documentId, fields),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['documents'] })
      onDone()
    },
  })

  const errors = mutation.error instanceof ApiError ? mutation.error.fieldErrors : {}
  const set = (name: keyof typeof fields) => (e: { target: { value: string } }) =>
    setFields((f) => ({ ...f, [name]: e.target.value }))
  const fieldError = (name: string) =>
    errors[name]?.length ? (
      <span role="alert" className="field-error">
        {errors[name].join(' ')}
      </span>
    ) : null

  function onSubmit(event: FormEvent) {
    event.preventDefault()
    mutation.mutate()
  }

  const filed = [document.tickerAsFiled, document.companyNameAsFiled].filter(Boolean).join(' · ')

  return (
    <form onSubmit={onSubmit} className="review-panel" aria-label={`Review ${document.title}`}>
      <h3>Review metadata: {document.title}</h3>
      <IssueList issues={document.metadata.issues} />
      {filed && <p className="muted">The filing itself says: {filed}</p>}
      <label>
        Ticker
        <input value={fields.ticker} maxLength={16} onChange={set('ticker')} />
        {fieldError('ticker')}
      </label>
      <label>
        Company name <span className="muted">(only needed for a new company)</span>
        <input value={fields.companyName} maxLength={200} onChange={set('companyName')} />
        {fieldError('companyName')}
      </label>
      <label>
        Filing type
        <select value={fields.filingType} onChange={set('filingType')}>
          {['10-K', '10-Q', '20-F', '6-K', 'OTHER'].map((t) => (
            <option key={t} value={t}>
              {t}
            </option>
          ))}
        </select>
        {fieldError('filingType')}
      </label>
      <label>
        Filing date
        <input type="date" value={fields.filingDate} onChange={set('filingDate')} />
        {fieldError('filingDate')}
      </label>
      <label>
        Period end
        <input type="date" value={fields.periodEnd} onChange={set('periodEnd')} />
        {fieldError('periodEnd')}
      </label>
      <label>
        Fiscal year <span className="muted">(leave empty to derive from the period end)</span>
        <input value={fields.fiscalYear} inputMode="numeric" pattern="[0-9]{4}" onChange={set('fiscalYear')} />
        {fieldError('fiscalYear')}
      </label>
      <button type="submit" disabled={mutation.isPending}>
        {mutation.isPending ? 'Confirming…' : 'Confirm and index'}
      </button>
      <button type="button" className="secondary" onClick={onDone}>
        Cancel
      </button>
      {mutation.isError && (
        <p role="alert" className="status status-bad">
          {mutation.error.message}
        </p>
      )}
    </form>
  )
}
