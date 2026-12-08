# AI_USAGE

## Tool
- Meta AI (code assistant), used to draft this repository: `backend/` (endpoints, schema, receipt / pricing logic), `frontend/` (React UI), and these documents.

## Where AI was wrong, and how it was caught
- **First receipt draft** used a separate sequence-style allocation that would leave gaps on rollback. Caught on review against the brief ("no gap even if a payment fails") and rewritten to allocate the counter row `FOR UPDATE` inside the same transaction as the payment insert.
- **First enrollment draft** returned `Guid.Empty` as a student-course id. Caught on review; the real id generated at insert time is now returned.
- **First `GET /students` draft** required `limit`/`offset` even though the spec says they default. Caught on review; defaults are `limit=100`, `offset=0`.
- **First frontend draft** used `fee` where the backend returns `currentFee` / `feeSnapshot`, showed per-course discount/payable that the backend never returns, treated the due-report as per-student rows, and sent `cashierName` instead of `initialPaymentCashierName` on enrollment. Caught by comparing `frontend/src/api.ts` field-by-field against `backend/Models.cs` + `backend/Endpoints/Api.cs`; fixed to the exact backend contract (see DECISIONS §13).
- **First frontend due-report** grouped rows client-side as if they were students. Caught the same way; backend already groups by program, so the UI now shows one row per program.

## What was checked by hand
- Every rule in the brief re-read against the code: discount rounding, fee snapshot, due check under lock, gapless receipt, one reversal only, Asia/Dhaka day in SQL, future-date check, idempotency replay.
- `tests/test_rules.py` run — all passed (discount, receipt, Dhaka day, 20-thread concurrency, reversal, snapshot).
- No .NET / Postgres build was run in this sandbox (no .NET SDK here) — run `dotnet build`, `docker compose up`, and `load-test/load_test.py` locally before submitting.
