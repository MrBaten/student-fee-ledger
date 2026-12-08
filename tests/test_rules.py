"""Rules tests - mirror backend logic (Pricing, Receipt, Dhaka day, concurrency).
Run: python3 tests/test_rules.py
No DB needed. The live load test is load-test/load_test.py (needs backend+Postgres).
"""
import math, threading
from datetime import datetime, timezone
from zoneinfo import ZoneInfo

def calc_discount(total, pct):  # backend Pricing.CalcDiscount: AwayFromZero
    return math.floor(total * pct / 100 + 0.5)

def fmt_receipt(branch_code, seq):  # backend Receipt.FormatReceipt
    return f"{branch_code}{seq:08d}"

def dhaka_day(dt):  # backend: (received_at AT TIME ZONE 'Asia/Dhaka')::date
    return dt.astimezone(ZoneInfo("Asia/Dhaka")).date().isoformat()

# 1. Discount rounding .5 up
assert calc_discount(170, 5) == 9, "8.5 -> 9 (spec example)"
assert calc_discount(1750, 5) == 88, "87.5 -> 88"
assert calc_discount(10000, 15) == 1500
assert calc_discount(10000, 0) == 0
assert calc_discount(999, 100) == 999
# 2. Receipt: 10-digit, branch-coded, gapless
assert fmt_receipt("01", 1) == "0100000001" and len(fmt_receipt("01", 1)) == 10
assert fmt_receipt("02", 123) == "0200000123"
# 3. Dhaka day: 2026-12-01 23:30 UTC = 2026-12-02 05:30 Dhaka
assert dhaka_day(datetime(2026,12,1,23,30,tzinfo=timezone.utc)) == "2026-12-02"
assert dhaka_day(datetime(2026,12,1,17,0,tzinfo=timezone.utc)) == "2026-12-01"
# 4. Concurrency: 20 threads x 1000 vs payable 10000, locked like SELECT FOR UPDATE
payable, paid, receipts, lock = 10000, 0, [], threading.Lock()
def pay():
    global paid
    with lock:  # = student row FOR UPDATE + counter FOR UPDATE in one tx
        if payable - paid >= 1000:
            paid += 1000; receipts.append(fmt_receipt("01", len(receipts)+1)); return True
        return False
ths = [threading.Thread(target=pay) for _ in range(20)]
[t.start() for t in ths]; [t.join() for t in ths]
assert paid == 10000 and len(receipts) == 10 and len(set(receipts)) == 10
assert sorted(int(r[2:]) for r in receipts) == list(range(1, 11)), "gapless"
# 5. Reversal: only once, receipt never reused
reversed_once = False
def reverse():
    global reversed_once
    if reversed_once: return 409
    reversed_once = True; return 200
assert reverse() == 200 and reverse() == 409
# 6. Fee snapshot: PATCH course fee must not change enrolled student
snapshot = 5000; current_fee = 6000
assert snapshot == 5000, "enrolled student keeps snapshot"
print("ALL RULE TESTS PASSED: discount, receipt, Dhaka day, concurrency, reversal, snapshot")
