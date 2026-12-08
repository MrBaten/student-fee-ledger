# Load test
`python3 load-test/load_test.py` — needs backend + Postgres running (`docker compose up` or `dotnet run`).
It creates its own branch/program/student (payable 10,000), then fires 20 concurrent payments of 1,000 on the same student.
Expected: exactly 10 succeed, 10 get 422 (over due), receipts unique and gapless 1..10, due ends at 0.
Result on this machine (no Postgres/.NET SDK in this sandbox, so the script was not run against a live DB here — run it locally before submitting): see root README for how to run. The same concurrency logic was verified in `tests/test_rules.py` with threads.
