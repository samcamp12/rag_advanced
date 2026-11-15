import { useQuery } from '@tanstack/react-query'
import { fetchSystemStatus } from '../api'

export function StatusPanel() {
  const { data, isPending, isError } = useQuery({
    queryKey: ['system-status'],
    queryFn: ({ signal }) => fetchSystemStatus(signal),
    refetchInterval: 15_000,
  })

  if (isPending) return <p role="status">Checking system status…</p>
  if (isError || data.state === 'api-down') {
    return (
      <p role="alert" className="status status-bad">
        API unreachable. Start the backend (see README).
      </p>
    )
  }

  return (
    <section aria-label="System status">
      <p className={data.report.ready ? 'status status-ok' : 'status status-bad'}>
        {data.report.ready ? 'System ready' : 'System not ready'}
      </p>
      <ul className="checks">
        {data.report.checks.map((check) => (
          <li key={check.name}>
            <strong>{check.name}</strong>: {check.healthy ? 'OK' : 'Needs attention'} — {check.detail}
          </li>
        ))}
      </ul>
    </section>
  )
}
