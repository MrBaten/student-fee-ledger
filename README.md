# Student Fee & Due Ledger — Onnorokom Projukti Limited

Take-home assignment: backend (.NET 8 + PostgreSQL + Redis) + frontend (React 18 + TypeScript).
No login. Cashier picks a branch from the dropdown at the top; all payments belong to that branch.

## Run (easiest)

```bash
docker compose up --build
# backend http://localhost:8080  (Swagger: /swagger, Health: /health)
# frontend http://localhost:5173
```

## Run without Docker

```bash
# 1. Postgres + Redis running locally
# 2. Backend
cd backend
export DATABASE_URL="postgres://postgres:postgres@localhost:5432/student_fee_ledger"
export REDIS_CONNECTION_STRING="localhost:6379"   # optional — API works without Redis
dotnet run                                         # http://localhost:8080
# 3. Frontend (new terminal)
cd frontend
echo "VITE_API_URL=http://localhost:8080" > .env
npm install && npm run dev                        # http://localhost:5173
```

Env vars: backend `DATABASE_URL` (or `POSTGRES_CONNECTION_STRING`), `REDIS_CONNECTION_STRING`, `PORT` (default 8080).
Frontend: `VITE_API_URL` (default `http://localhost:8080`).

## API (12 endpoints)

| # | Method & Path | What |
|---|---|---|
| 1 | POST /branches | Create branch |
| 2 | GET /branches | All branches |
| 3 | POST /programs | Create program with courses |
| 4 | GET /programs | All programs, courses + current fee |
| 5 | PATCH /courses/{courseId} | Change course fee (enrolled students keep snapshot) |
| 6 | POST /students | Enroll (optional `initialPaymentAmount` in same transaction) |
| 7 | GET /students | All students, with due (`?search=` `?branchId=` `?programId=`) |
| 8 | GET /students/{studentId} | Full account |
| 9 | POST /students/{studentId}/payments | Take money (Idempotency-Key header) |
| 10 | POST /payments/{paymentId}/reversal | Reverse (once only, 409 on second) |
| 11 | GET /branches/{branchId}/collections?date=YYYY-MM-DD | Daily collection (Asia/Dhaka day) |
| 12 | GET /branches/{branchId}/due-report | Bonus: due grouped by program |

Errors: `{ error, message }` — 400 validation, 404 not found, 409 already reversed / duplicate, 422 over due / future date.

## Tests

```bash
python3 tests/test_rules.py        # discount, receipt, Dhaka day, concurrency, reversal, snapshot — no DB needed
BASE_URL=http://localhost:8080 python3 load-test/load_test.py   # needs backend + Postgres: 20 concurrent payments, exactly 10 succeed
```

## Documents

- [`DECISIONS.md`](DECISIONS.md) — assumptions where the spec was silent, trade-offs, what would change in production.
- [`AI_USAGE.md`](AI_USAGE.md) — which AI tool, where, where it was wrong and how it was caught.
- [`backend/README.md`](backend/README.md) — backend details. [`frontend/README.md`](frontend/README.md) — frontend details.
