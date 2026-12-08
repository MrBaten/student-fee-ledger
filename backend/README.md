# Student Fee & Due Ledger — Backend

.NET 8 Minimal API + PostgreSQL. No login. All money in whole taka.
All dates in reports are Asia/Dhaka. See `../DECISIONS.md`.

## Run

```bash
cd backend
export DATABASE_URL="postgres://postgres:postgres@localhost:5432/student_fee_ledger"
export REDIS_CONNECTION_STRING="localhost:6379"   # optional; API works without Redis
dotnet run                                         # http://localhost:8080
```

Env vars (first set wins for Postgres):

| Var | Purpose |
|---|---|
| `DATABASE_URL` | `postgres://user:pass@host:port/db` |
| `POSTGRES_CONNECTION_STRING` / `ConnectionStrings__Default` | Npgsql connection string |
| `REDIS_CONNECTION_STRING` / `REDIS_URL` | Redis, optional |
| `PORT` / `ASPNETCORE_URLS` | Port, default `http://localhost:8080` |

Swagger: `http://localhost:8080/swagger` · Health: `GET /health`

## API (12 endpoints)

| # | Endpoint |
|---|---|
| 1 | `POST /branches` |
| 2 | `GET /branches` |
| 3 | `POST /programs` |
| 4 | `GET /programs` |
| 5 | `PATCH /courses/{courseId}` |
| 6 | `POST /students` (optional `initialPaymentAmount` in the same transaction) |
| 7 | `GET /students?search=&branchId=&programId=&limit=&offset=` |
| 8 | `GET /students/{studentId}` |
| 9 | `POST /students/{studentId}/payments` |
| 10 | `POST /payments/{paymentId}/reversal` |
| 11 | `GET /branches/{branchId}/collections?date=YYYY-MM-DD` |
| 12 | `GET /branches/{branchId}/due-report` (bonus) |

Errors are always `{ error, message }`: `400` validation, `404` not found,
`409` already reversed / duplicate payment, `422` over-due / future date / business rule.

## Key rules (implemented in `Endpoints/Api.cs`, `Services/`)

- Discount: `round(totalFee * discountPercent / 100)`, .5 up (`AwayFromZero`).
- Receipt: `branchCode(2) + seq(8)`, e.g. `0100000001`. Seq is allocated on the
  `branch_receipt_counters` row locked `FOR UPDATE`, in the **same transaction**
  as the payment insert — rollback rolls the counter back, so no gap, no reuse.
- Payment / reversal on one student: student row locked `FOR UPDATE`, so
  concurrent requests serialise; due is never exceeded.
- Double-click: send `Idempotency-Key` header (or body `idempotencyKey`).
  A replay returns the original payment, no duplicate.
- Reversal: one only (`409` on second), receipt is never reused.
- Collection: payment counts on its `receivedAt` day, reversal on its
  `reversedAt` day, both in Asia/Dhaka (SQL `AT TIME ZONE 'Asia/Dhaka'`).
