import type { MetadataIssue } from '../documents'

const label = { blocking: 'Needs review', warning: 'Check', info: 'Note' } as const
const rank = { blocking: 0, warning: 1, info: 2 } as const

export function IssueList({ issues }: { issues: MetadataIssue[] }) {
  if (issues.length === 0) return null
  const sorted = [...issues].sort((a, b) => rank[a.severity] - rank[b.severity])

  return (
    <ul className="issues">
      {sorted.map((issue) => (
        <li key={`${issue.code}-${issue.field}`} className={`issue issue-${issue.severity}`}>
          <strong>{label[issue.severity]}:</strong> {issue.message}
        </li>
      ))}
    </ul>
  )
}
