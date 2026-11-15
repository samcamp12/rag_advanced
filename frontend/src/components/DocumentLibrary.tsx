import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { isActive, listDocuments, retryJob, type DocumentSummary } from '../documents'

function StatusCell({ document }: { document: DocumentSummary }) {
  const version = document.currentVersion
  if (!version) return <span>—</span>
  const job = version.latestJob

  return (
    <>
      <span className={`badge badge-${version.status}`}>{version.status}</span>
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
      <table className="documents">
        <thead>
          <tr>
            <th>Title</th>
            <th>Company</th>
            <th>Type</th>
            <th>FY</th>
            <th>Status</th>
            <th>Chunks</th>
            <th>Actions</th>
          </tr>
        </thead>
        <tbody>
          {data.items.map((d) => (
            <tr key={d.documentId}>
              <td>
                {d.title}
                <div className="muted">{d.currentVersion?.filename}</div>
              </td>
              <td>{d.ticker}</td>
              <td>{d.filingType}</td>
              <td>{d.fiscalYear ?? '—'}</td>
              <td>
                <StatusCell document={d} />
              </td>
              <td>{d.currentVersion?.chunkCount ?? 0}</td>
              <td>
                <a href={`/api/documents/${d.documentId}/file`} download>
                  Download
                </a>
                {d.currentVersion?.status === 'failed' && d.currentVersion.latestJob && (
                  <button
                    type="button"
                    disabled={retry.isPending}
                    onClick={() => retry.mutate(d.currentVersion!.latestJob!.jobId)}
                  >
                    Retry
                  </button>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </>
  )
}
