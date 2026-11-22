export type JobStatus = 'pending' | 'running' | 'completed' | 'failed'
export type VersionStatus = 'needs_review' | 'pending' | 'indexing' | 'ready' | 'failed'
export type IssueSeverity = 'info' | 'warning' | 'blocking'

export interface MetadataIssue {
  field: string
  code: string
  severity: IssueSeverity
  message: string
}

export interface DocumentMetadata {
  sources: Record<string, string>
  issues: MetadataIssue[]
  proposedTicker: string | null
  proposedCompanyName: string | null
  confirmedAt: string | null
}

export interface JobView {
  jobId: string
  documentVersionId: string
  status: JobStatus
  stage: string | null
  attempts: number
  createdAt: string
  startedAt: string | null
  completedAt: string | null
  lastError: string | null
}

export interface VersionView {
  versionId: string
  versionNumber: number
  filename: string
  status: VersionStatus
  uploadedAt: string
  chunkCount: number
  latestJob: JobView | null
  isCurrent?: boolean
}

export interface DocumentSummary {
  documentId: string
  title: string
  ticker: string | null
  companyName: string | null
  filingType: string
  fiscalYear: number | null
  fiscalQuarter: number | null
  filingDate: string | null
  periodEnd: string | null
  accessionNumber: string | null
  tickerAsFiled: string | null
  companyNameAsFiled: string | null
  sourceUrl: string | null
  createdAt: string
  metadata: DocumentMetadata
  currentVersion: VersionView | null
}

export interface PagedResult<T> {
  items: T[]
  page: number
  pageSize: number
  totalCount: number
}

export interface UploadResponse {
  documentId: string
  versionId: string
  jobId: string | null
  duplicate?: boolean
  needsReview?: boolean
  issues?: MetadataIssue[]
}

export interface UploadFields {
  file: File
  ticker?: string
  companyName?: string
  title?: string
  filingType?: string
  fiscalYear?: string
  filingDate?: string
  periodEnd?: string
  sourceUrl?: string
}

export interface ConfirmFields {
  ticker?: string
  companyName?: string
  filingType?: string
  filingDate?: string
  periodEnd?: string
  fiscalYear?: string
}

/** Field-level messages keyed by API field name; `_` holds errors not tied to a field. */
export class ApiError extends Error {
  readonly fieldErrors: Record<string, string[]>

  constructor(message: string, fieldErrors: Record<string, string[]> = {}) {
    super(message)
    this.fieldErrors = fieldErrors
  }
}

export async function toApiError(response: Response): Promise<ApiError> {
  try {
    const body = (await response.json()) as { errors?: Record<string, string[]>; detail?: string; title?: string }
    if (body.errors) return new ApiError('Please fix the highlighted fields.', body.errors)
    return new ApiError(body.detail ?? body.title ?? `Request failed (HTTP ${response.status}).`)
  } catch {
    return new ApiError(`Request failed (HTTP ${response.status}).`)
  }
}

export async function replaceDocument(documentId: string, file: File): Promise<UploadResponse> {
  const form = new FormData()
  form.append('file', file)
  const response = await fetch(`/api/documents/${documentId}/versions`, { method: 'POST', body: form })
  if (!response.ok) throw await toApiError(response)
  return await response.json() as UploadResponse
}

export async function getDocument(documentId: string, signal?: AbortSignal): Promise<{ summary: DocumentSummary; versions: VersionView[] }> {
  const response = await fetch(`/api/documents/${documentId}`, { signal })
  if (!response.ok) throw await toApiError(response)
  return await response.json()
}

export async function uploadDocument(fields: UploadFields): Promise<UploadResponse> {
  const form = new FormData()
  form.append('file', fields.file)
  for (const key of ['ticker', 'companyName', 'title', 'filingType', 'fiscalYear', 'filingDate', 'periodEnd', 'sourceUrl'] as const) {
    const value = fields[key]?.trim()
    if (value) form.append(key, value)
  }

  let response: Response
  try {
    response = await fetch('/api/documents', { method: 'POST', body: form })
  } catch {
    throw new ApiError('API unreachable. Start the backend (see README).')
  }
  if (!response.ok) throw await toApiError(response)
  return (await response.json()) as UploadResponse
}

export async function listDocuments(signal?: AbortSignal): Promise<PagedResult<DocumentSummary>> {
  const response = await fetch('/api/documents?pageSize=100', { signal })
  if (!response.ok) throw await toApiError(response)
  return (await response.json()) as PagedResult<DocumentSummary>
}

export async function confirmMetadata(documentId: string, fields: ConfirmFields): Promise<void> {
  const body: Record<string, string | number> = {}
  for (const key of ['ticker', 'companyName', 'filingType', 'filingDate', 'periodEnd'] as const) {
    const value = fields[key]?.trim()
    if (value) body[key] = value
  }
  const year = fields.fiscalYear?.trim()
  if (year) body.fiscalYear = Number(year)

  let response: Response
  try {
    response = await fetch(`/api/documents/${documentId}/confirm-metadata`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    })
  } catch {
    throw new ApiError('API unreachable. Start the backend (see README).')
  }
  if (!response.ok) throw await toApiError(response)
}

export async function retryJob(jobId: string): Promise<void> {
  const response = await fetch(`/api/ingestion-jobs/${jobId}/retry`, { method: 'POST' })
  if (!response.ok) throw await toApiError(response)
}

export async function removeDocument(documentId: string): Promise<void> {
  const response = await fetch(`/api/documents/${documentId}`, { method: 'DELETE' })
  if (!response.ok) throw await toApiError(response)
}

export function isActive(status: VersionStatus): boolean {
  return status === 'pending' || status === 'indexing'
}
