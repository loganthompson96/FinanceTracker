export class ApiError extends Error {
  readonly status: number;
  readonly errors?: Record<string, string[]>;

  constructor(status: number, message: string, errors?: Record<string, string[]>) {
    super(message);
    this.status = status;
    this.errors = errors;
  }
}

export const VAULT_LOCKED_EVENT = "ft:vault-locked";

type Problem = { title?: string; detail?: string; errors?: Record<string, string[]> };

async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  const headers: Record<string, string> = { Accept: "application/json" };
  let payload: BodyInit | undefined;
  if (body instanceof FormData) {
    payload = body;
  } else if (body !== undefined) {
    headers["Content-Type"] = "application/json";
    payload = JSON.stringify(body);
  }
  if (method !== "GET") {
    // Required by the server's CSRF guard; a cross-site form or <img> can't set custom headers.
    headers["X-Requested-With"] = "FinanceTracker";
  }

  const response = await fetch(path, { method, headers, body: payload, credentials: "same-origin", cache: "no-store" });

  if (response.status === 401 || response.status === 423) {
    window.dispatchEvent(new Event(VAULT_LOCKED_EVENT));
  }

  if (!response.ok) {
    let problem: Problem = {};
    try {
      problem = (await response.json()) as Problem;
    } catch {
      /* non-JSON error */
    }
    const fieldErrors = problem.errors ? Object.values(problem.errors).flat().join(" ") : "";
    throw new ApiError(response.status, problem.detail || fieldErrors || problem.title || `Request failed (${response.status})`, problem.errors);
  }

  if (response.status === 204) return undefined as T;
  const text = await response.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

export const api = {
  get: <T>(path: string) => request<T>("GET", path),
  post: <T>(path: string, body?: unknown) => request<T>("POST", path, body ?? {}),
  put: <T>(path: string, body: unknown) => request<T>("PUT", path, body),
  patch: <T>(path: string, body: unknown) => request<T>("PATCH", path, body),
  del: <T>(path: string) => request<T>("DELETE", path),
  upload: <T>(path: string, form: FormData) => request<T>("POST", path, form),
};
