# DECISIONS — Student Fee & Due Ledger

Where the brief was silent, these decisions were taken, with reasons.

## 1. Money & discount
- All money `long` (whole taka) in code and `BIGINT` in Postgres. No float/double anywhere.
- Discount = `round(totalFee * discountPercent / 100)`, `.5` up via
  `MidpointRounding.AwayFromZero` (spec example: 8.5 -> 9; brief also gives 87.5 -> 88).
- `discountPercent` 0–100, max 2 decimals — checked in `Pricing.IsValidDiscount`.

## 2. Fee snapshot
- At enrollment, each chosen course's name + fee is copied into `student_courses`.
  `PATCH /courses/{id}` only changes `courses.current_fee`, so enrolled students
  never change. This is the simplest correct snapshot; no version table needed.

## 3. Receipts — gapless, per branch, under concurrency
- Table `branch_receipt_counters(branch_id, last_seq)`, one row per branch,
  created in the same transaction as the branch.
- Payment flow (one DB transaction): lock counter row `FOR UPDATE` ->
  `seq = last_seq + 1` -> format `branchCode + seq(D8)` -> insert payment ->
  update counter -> commit. Rollback rolls the counter back: no gap, no reuse.
- Branch codes: `max + 1`, formatted `01, 02, ...` (max 99 branches), allocated
  under `pg_advisory_xact_lock` inside the transaction. DB lock, not an in-memory
  lock, so multiple instances are safe. A sequence/`GENERATED` counter was not
  used because a sequence cannot roll back and would leave gaps.
- Reversed receipts are never reused: the counter only moves forward.

## 4. Concurrency — due can never be exceeded
- Payment and reversal both lock the student row `FOR UPDATE` first, then
  recompute `due = totalPayable - SUM(active payments)` inside the same
  transaction. No in-memory locks, so multi-instance is safe.

## 5. `POST /students` — optional initial payment
- Spec has no separate "pay at enrollment" call, but enrolment "can pay any
  amount". So `POST /students` accepts optional `initialPaymentAmount` (+
  `initialPaymentCashierName`, `initialPaymentIdempotencyKey`). If `> 0`, the
  payment is created in the **same** transaction as the student, with the same
  receipt rules, and is validated `<= payable`. If absent/0, no payment.
  Without this, a client would need two calls and could leave a student with
  no payment after a crash between them.

## 6. `receivedAt` in payments
- `POST /payments` accepts optional `receivedAt` (for back-dated / "when the
  money was taken" input). If absent, server time (`TimeProvider` UTC) is used.
- Future check: `receivedAt > now + 60s` -> `422`. The 60s is clock-skew
  allowance; it is the only tolerance — no other future date is accepted.

## 7. Idempotency (double-click)
- `POST /payments` accepts `Idempotency-Key` header (preferred) or body
  `idempotencyKey`. Stored in `payments.idempotency_key` (nullable, unique).
  A replay returns the original payment (`200`), never a second payment.
  A race that hits the unique constraint is caught (`23505`) and also returns
  the original. Frontend must also disable the button while submitting.
- Reversal has no idempotency key in the spec: the `409` on second reversal
  plus frontend disable covers it.

## 8. Collections & "day"
- "Day" is always Asia/Dhaka, computed in SQL:
  `(received_at AT TIME ZONE 'Asia/Dhaka')::date`. Server/client timezone is
  irrelevant. Payment counts on its `receivedAt` day, reversal on its
  `reversedAt` day, in the payment's branch — so reversing on day 2 never
  changes the day-1 report.
- Timestamps are `timestamptz` (UTC) everywhere; only display/report grouping
  uses Asia/Dhaka.

## 9. Mobile
- Stored with spaces stripped (`+8801712345678`). Validated
  `^\+?\d{10,15}$`. Dashes are not accepted — spec only allows stripping spaces.

## 10. Redis — what is cached, and what is not
- Cached (60s TTL): `GET /branches`, `GET /programs` only. Both are
  read-mostly setup data, and both are invalidated on write.
- NOT cached: students, payments, collections, due-report. Those are money
  data — a stale read could let a cashier take money over due.
- If Redis is down or unset, the API logs a warning and continues without
  cache. Redis must never take the ledger down.

## 11. Bonus due-report
- `GET /branches/{branchId}/due-report` groups that branch's students by
  program: `programId, programName, studentCount, totalPayable, totalPaid,
  totalDue`. Only programs that have students in that branch appear.

## 12. Errors
- `{ error, message }` everywhere. `400` validation, `404` not found,
  `409` already reversed / duplicate payment, `422` over-due / future date /
  business rule. Messages are short, Bengali-friendly English.

## 13. Frontend — field names & display
- Frontend types match backend JSON exactly (`currentFee`, `feeSnapshot`, `paymentsReceived`/`reversals`). No fallback field names — a mismatch must fail visibly, not silently show wrong data.
- Student list has no `programName` from backend, so the frontend resolves it from the already-loaded programs list (`programId -> name`).
- Due-report is grouped by program (backend), so the UI shows one row per program, not one row per student.
- Student details shows course fee snapshots only. Discount is on the total, not per course, so no per-course discount/payable is shown — that would invent numbers the backend does not return.

## 14. What would change in production
- Real auth (the brief says no login — kept as specified), audit log for
  reversals, rate limiting, Postgres connection pooling tuning, Redis
  Sentinel/cluster, structured logging + metrics, and a migration tool
  (e.g. EF / DbUp) instead of `EnsureSchemaAsync` — the current schema
  bootstrap is fine for the assignment but is not a versioned migration.
