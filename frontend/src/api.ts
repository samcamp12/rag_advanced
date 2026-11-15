export interface HealthCheckResult {
  name: string
  healthy: boolean
  detail: string
}

export interface ReadinessReport {
  ready: boolean
  checks: HealthCheckResult[]
}

export type SystemStatus =
  | { state: 'api-down' }
  | { state: 'reachable'; report: ReadinessReport }

/** The API answers 503 with a report body when it is up but a dependency is not ready. */
export async function fetchSystemStatus(signal?: AbortSignal): Promise<SystemStatus> {
  let response: Response
  try {
    response = await fetch('/api/health/ready', { signal })
  } catch (error) {
    if (signal?.aborted) throw error
    return { state: 'api-down' }
  }

  if (response.status === 200 || response.status === 503) {
    try {
      return { state: 'reachable', report: (await response.json()) as ReadinessReport }
    } catch {
      return { state: 'api-down' }
    }
  }
  return { state: 'api-down' }
}
