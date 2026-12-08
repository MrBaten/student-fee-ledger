// All backend calls go through fetch here. Base URL from VITE_API_URL.
// Field names match backend JSON exactly (camelCase). No fallbacks.

export const API_URL =
  (import.meta.env.VITE_API_URL as string | undefined)?.replace(/\/$/, '') ||
  'http://localhost:8080';

export type Id = string;

export interface Branch { id: Id; name: string; receiptBranchCode: string; createdAt: string; }
export interface Course { id: Id; programId: Id; name: string; currentFee: number; createdAt: string; }
export interface Program { id: Id; name: string; createdAt: string; courses: Course[]; }
export interface Payment {
  id: Id; studentId: Id; branchId: Id; amount: number; receiptNumber: string;
  receivedAt: string; cashierName: string; status: string;
  reversedAt: string | null; reversalReason: string | null;
}
export interface StudentCourse { id: Id; courseId: Id; courseName: string; feeSnapshot: number; }
export interface StudentDetail {
  id: Id; branchId: Id; programId: Id; name: string; mobile: string;
  discountPercent: number; totalFee: number; totalDiscount: number; totalPayable: number;
  totalPaid: number; due: number; createdAt: string;
  courses: StudentCourse[]; payments: Payment[];
}
export interface StudentSummary {
  id: Id; branchId: Id; programId: Id; name: string; mobile: string;
  discountPercent: number; totalFee: number; totalDiscount: number; totalPayable: number;
  totalPaid: number; due: number; createdAt: string;
}
export interface DailyCollection {
  date: string; branchId: Id; totalReceived: number; totalReversed: number; net: number;
  receivedCount: number; reversedCount: number;
  paymentsReceived: Payment[]; reversals: Payment[];
}
export interface DueRow {
  programId: Id; programName: string; studentCount: number;
  totalPayable: number; totalPaid: number; totalDue: number;
}

async function req<T>(path: string, options: RequestInit = {}): Promise<T> {
  let res: Response;
  try {
    res = await fetch(`${API_URL}${path}`, {
      ...options,
      headers: { 'Content-Type': 'application/json', ...(options.headers || {}) },
    });
  } catch {
    throw new Error('Cannot reach the server. Check that the backend is running.');
  }
  if (!res.ok) {
    let message = `Request failed (${res.status})`;
    try { const d = await res.json(); message = d.message || d.error || message; } catch { /* keep default */ }
    throw new Error(message);
  }
  if (res.status === 204) return null as T;
  return (await res.json()) as T;
}

export const getBranches = () => req<Branch[]>('/branches');
export const createBranch = (name: string) =>
  req<Branch>('/branches', { method: 'POST', body: JSON.stringify({ name }) });

export const getPrograms = () => req<Program[]>('/programs');
export const createProgram = (name: string, courses: { name: string; fee: number }[]) =>
  req<Program>('/programs', { method: 'POST', body: JSON.stringify({ name, courses }) });
export const updateCourseFee = (courseId: Id, fee: number) =>
  req<Course>(`/courses/${courseId}`, { method: 'PATCH', body: JSON.stringify({ fee }) });

export const createStudent = (payload: {
  branchId: Id; programId: Id; name: string; mobile: string;
  discountPercent: number; courseIds: Id[];
  initialPaymentAmount?: number; initialPaymentCashierName?: string; initialPaymentIdempotencyKey?: string;
}) => req<StudentDetail>('/students', { method: 'POST', body: JSON.stringify(payload) });

export const getStudents = (search: string, branchId: Id) =>
  req<StudentSummary[]>(`/students?search=${encodeURIComponent(search)}&branchId=${encodeURIComponent(branchId)}`);
export const getStudent = (id: Id) => req<StudentDetail>(`/students/${id}`);

export const createPayment = (studentId: Id, amount: number, cashierName: string) =>
  req<Payment>(`/students/${studentId}/payments`, {
    method: 'POST',
    headers: { 'Idempotency-Key': crypto.randomUUID() },
    body: JSON.stringify({ amount, cashierName }),
  });
export const reversePayment = (paymentId: Id, reason: string) =>
  req<Payment>(`/payments/${paymentId}/reversal`, { method: 'POST', body: JSON.stringify({ reason }) });

export const getDailyCollection = (branchId: Id, date: string) =>
  req<DailyCollection>(`/branches/${branchId}/collections?date=${encodeURIComponent(date)}`);
export const getDueReport = (branchId: Id) =>
  req<DueRow[]>(`/branches/${branchId}/due-report`);
