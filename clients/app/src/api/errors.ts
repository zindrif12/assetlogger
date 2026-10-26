import type { ProblemItemDto } from "./types";

// Lives apart from client.ts so mock.ts can throw the same class the screens test with instanceof.
export class ApiError extends Error {
  constructor(public status: number, public code: string | null, message: string, public problems: ProblemItemDto[] = []) { super(message); }
}
