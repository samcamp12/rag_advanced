export type JobStatus = 'pending' | 'running' | 'completed' | 'failed'
export type VersionStatus = 'pending' | 'indexing' | 'ready' | 'failed'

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
}

export interface DocumentSummary {
  documentId: string
  title: string
  ticker: string
  companyName: string
  filingType: string
  fiscalYear: number | null
  periodEnd: string | null
  sourceUrl: string | null
  createdAt: string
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
  jobId: string
  duplicate?: boolean
}

export interface UploadFields {
  file: File
  ticker: string
  companyName?: string
  title?: string
  filingType?: string
  fiscalYear?: string
  periodEnd?: string
  sourceUrl?: string
}

/** Field-level messages keyed by API field name; `_` holds errors not tied to a field. */
export class ApiError extends Error {
  readonly fieldErrors: Record<string, string[]>

  constructor(message: string, fieldErrors: Record<string, string[]> = {}) {
    super(message)
    this.fieldErrors = fieldErrors
  }
}

async function toApiError(response: Response): Promise<ApiError> {
  try {
    const body = (await response.json()) as { errors?: Record<string, string[]>; detail?: string; title?: string }
    if (body.errors) return new ApiError('Please fix the highlighted fields.', body.errors)
    return new ApiError(body.detail ?? body.title ?? `Request failed (HTTP ${response.status}).`)
  } catch {
    return new ApiError(`Request failed (HTTP ${response.status}).`)
  }
}

export async function uploadDocument(fields: UploadFields): Promise<UploadResponse> {
  const form = new FormData()
  form.append('file', fields.file)
  for (const key of ['ticker', 'companyName', 'title', 'filingType', 'fiscalYear', 'periodEnd', 'sourceUrl'] as const) {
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

export async function retryJob(jobId: string): Promise<void> {
  const response = await fetch(`/api/ingestion-jobs/${jobId}/retry`, { method: 'POST' })
  if (!response.ok) throw await toApiError(response)
}

export function isActive(status: VersionStatus): boolean {
  return status === 'pending' || status === 'indexing'
}
