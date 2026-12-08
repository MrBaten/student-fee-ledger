# Student Fee & Due Ledger — Frontend

Simple frontend for the Student Fee & Due Ledger backend. No login, no router, no UI library.

## Run

```bash
npm install
cp .env.example .env
npm run dev
```

Open http://localhost:5173

## Config

| Variable | Default | Meaning |
| --- | --- | --- |
| `VITE_API_URL` | `http://localhost:8080` | Backend base URL |

## How it works

- Top bar: choose a Branch. The choice is saved as `selectedBranchId` in localStorage.
- Tabs: Setup | Enroll | Students | Daily Collection | Due Report.
- Enroll shows a live preview: Total Fee, Discount (`Math.floor(x + 0.5)`), Payable.
- Take Money uses `Idempotency-Key: crypto.randomUUID()` so a double-click cannot charge twice.
- All dates use `Intl.DateTimeFormat('en-GB', { timeZone: 'Asia/Dhaka' })` — see `formatDhaka()` in `src/lib.ts`.

## Files

- `src/App.tsx` — all tabs and screens
- `src/api.ts` — all backend calls via `fetch`
- `src/lib.ts` — Dhaka date + discount helpers
- `src/index.css` — the only stylesheet
