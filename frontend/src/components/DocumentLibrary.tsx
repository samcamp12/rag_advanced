import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Fragment, useState } from 'react'
import { isActive, listDocuments, removeDocument, retryJob, type DocumentSummary } from '../documents'
import { ReviewPanel } from './ReviewPanel'
import { VersionPanel } from './VersionPanel'

function fiscalLabel(d: DocumentSummary) {
  if (d.fiscalYear === null) return '—'
  return d.fiscalQuarter === null ? `FY${d.fiscalYear}` : `FY${d.fiscalYear} Q${d.fiscalQuarter}`
}

function StatusCell({ document }: { document: DocumentSummary }) {
  const version = document.currentVersion
  if (!version) return <span>—</span>
  const job = version.latestJob

  return (
    <>
      <span className={`badge badge-${version.status}`}>{version.status.replace('_', ' ')}</span>
      {isActive(version.status) && job?.stage && <span className="muted"> {job.stage}…</span>}
      {version.status === 'failed' && job?.lastError && (
        <div role="alert" className="field-error">
          {job.lastError}
        </div>
      )}
    </>
  )
}

export function DocumentLibrary() {
  const queryClient = useQueryClient()
  const [reviewing, setReviewing] = useState<string | null>(null)
  const [versions, setVersions] = useState<string | null>(null)
  const { data, isPending, isError, error } = useQuery({
    queryKey: ['documents'],
    queryFn: ({ signal }) => listDocuments(signal),
    refetchInterval: (query) =>
      query.state.data?.items.some((d) => d.currentVersion && isActive(d.currentVersion.status)) ? 2000 : false,
  })
  const retry = useMutation({
    mutationFn: retryJob,
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ['documents'] }),
  })
  const remove = useMutation({
    mutationFn: removeDocument,
    onSuccess: async (_, documentId) => {
      setReviewing((current) => current === documentId ? null : current)
      await queryClient.invalidateQueries({ queryKey: ['documents'] })
    },
  })

  if (isPending) return <p role="status">Loading documents…</p>
  if (isError) {
    return (
      <p role="alert" className="status status-bad">
        Could not load documents: {error.message}
      </p>
    )
  }
  if (data.items.length === 0) return <p className="muted">No documents yet. Upload a Markdown file above.</p>

  return (
    <>
      {retry.isError && <p role="alert" className="status status-bad">{retry.error.message}</p>}
      {remove.isError && <p role="alert" className="status status-bad">Could not remove document: {remove.error.message}</p>}
      <table className="documents">
        <thead>
          <tr>
            <th>Title</th>
            <th>Company</th>
            <th>Type</th>
            <th>Period end</th>
            <th>Fiscal</th>
            <th>Filed</th>
            <th>Status</th>
            <th>Chunks</th>
            <th>Actions</th>
          </tr>
        </thead>
        <tbody>
          {data.items.map((d) => (
            <Fragment key={d.documentId}>
              <tr>
                <td>
                  {d.title}
                  <div className="muted">{d.currentVersion?.filename}</div>
                  {d.currentVersion && <div className="muted">Version {d.currentVersion.versionNumber}</div>}
                </td>
                <td>
                  {d.ticker ?? '—'}
                  {d.tickerAsFiled && d.tickerAsFiled !== d.ticker && (
                    <div className="muted">filed as {d.tickerAsFiled}</div>
                  )}
                </td>
                <td>{d.filingType}</td>
                <td>{d.periodEnd ?? '—'}</td>
                <td>{fiscalLabel(d)}</td>
                <td>{d.filingDate ?? '—'}</td>
                <td>
                  <StatusCell document={d} />
                </td>
                <td>{d.currentVersion?.chunkCount ?? 0}</td>
                <td>
                  <a href={`/api/documents/${d.documentId}/file`} download>
                    Download
                  </a>
                  <button type="button" onClick={() => setVersions(versions === d.documentId ? null : d.documentId)}>Replace file / versions</button>
                  {d.currentVersion?.status === 'needs_review' && (
                    <button type="button" onClick={() => setReviewing(d.documentId)}>
                      Review
                    </button>
                  )}
                  {d.currentVersion?.status === 'failed' && d.currentVersion.latestJob && (
                    <button
                      type="button"
                      disabled={retry.isPending || remove.isPending}
                      onClick={() => retry.mutate(d.currentVersion!.latestJob!.jobId)}
                    >
                      Retry
                    </button>
                  )}
                  <button
                    type="button"
                    disabled={remove.isPending || retry.isPending || !!(d.currentVersion && isActive(d.currentVersion.status))}
                    title={d.currentVersion && isActive(d.currentVersion.status) ? 'Wait for indexing to finish before removing this document.' : undefined}
                    onClick={() => {
                      if (window.confirm(`Remove "${d.title}"? This permanently deletes all file versions and indexed chunks. Earlier chat sources will no longer open.`)) {
                        remove.mutate(d.documentId)
                      }
                    }}
                  >
                    {remove.isPending && remove.variables === d.documentId ? 'Removing…' : 'Remove'}
                  </button>
                </td>
              </tr>
              {versions === d.documentId && <tr><td colSpan={9} className="review-cell">
                <VersionPanel document={d} onDone={() => setVersions(null)} />
              </td></tr>}
              {reviewing === d.documentId && d.currentVersion?.status === 'needs_review' && (
                <tr>
                  <td colSpan={9} className="review-cell">
                    <ReviewPanel document={d} onDone={() => setReviewing(null)} />
                  </td>
                </tr>
              )}
            </Fragment>
          ))}
        </tbody>
      </table>
    </>
  )
}
