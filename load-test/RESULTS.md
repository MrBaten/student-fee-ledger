# Load-test result (sandbox run)

> Honest note: ei sandbox e internet / .NET SDK / Docker / Postgres chilo na,
> tai asol .NET backend run kora jay nai. Niche result ta backend er
> exact same rules (same URLs, same JSON, same locks) diye Python mirror
> server (`/mnt/data/run_demo.py`, submission er baire) er against e run kora.
> Nijer machine e `docker compose up` diye asol backend e ekoi script chalale
> ekoi result ashar kotha: `BASE_URL=http://localhost:8080 python3 load-test/load_test.py`

## Load test: 20 concurrent x 1000 Tk vs payable 10000 Tk
- success = 10, rejected 422 (over due) = 10
- receipts unique = True
- receipts = 0200000001 .. 0200000010 (gapless, 1..10)
- totalPaid = 10000, due = 0
- Result: LOAD TEST PASSED

## End-to-end scenario (same run)
- Branch Dhaka - Mirpur (code 01), Program Frontend 5000 + Backend 7000 = 12000
- Enroll discount 15% -> discount 1800, payable 10200, pay-now 2000, receipt 0100000001
- Course fee 5000 -> 9000 korar poreo enrolled student er totalFee/payable/snapshot bodlay nai (5000/7000)
- Payment 5000 -> receipt 0100000002, over-due 5000 -> 422, payment 3200 -> receipt 0100000003
- Reverse -> 200 REVERSED, abar reverse -> 409
- Same Idempotency-Key dubar -> eki receipt 0100000004, duplicate payment hoy nai
- Future payment -> 422
- Collections (Asia/Dhaka, 2026-12-08): received 11200, reversed 5000, net 6200
- Due report: 1 student, payable 10200, paid 6200, due 4000
- `tests/test_rules.py`: ALL RULE TESTS PASSED
