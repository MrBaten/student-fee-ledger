"""Load test: N concurrent payments on the SAME student must never exceed due,
must never duplicate/reuse a receipt, and must leave no receipt gap.
Usage: BASE_URL=http://localhost:8080 python3 load-test/load_test.py
Needs: backend + Postgres running, and a student created by seed below.
The script creates its own branch/program/student, then fires concurrent payments.
"""
import os, json, threading, urllib.request, uuid

BASE = os.environ.get("BASE_URL", "http://localhost:8080")

def call(method, path, body=None, headers=None):
    req = urllib.request.Request(BASE + path, method=method,
        data=json.dumps(body).encode() if body is not None else None,
        headers={"Content-Type": "application/json", **(headers or {})})
    try:
        with urllib.request.urlopen(req, timeout=10) as r:
            return r.status, json.loads(r.read() or b"{}")
    except urllib.error.HTTPError as e:
        return e.code, json.loads(e.read() or b"{}")

def main():
    _, branch = call("POST", "/branches", {"name": "LoadTest Branch"})
    _, prog = call("POST", "/programs", {"name": "LoadTest Program",
        "courses": [{"name": "Course A", "fee": 10000}]})
    course_id = prog["courses"][0]["id"]
    _, stu = call("POST", "/students", {"branchId": branch["id"], "programId": prog["id"],
        "name": "Load Test", "mobile": "+8801712345678", "discountPercent": 0, "courseIds": [course_id]})
    sid, payable = stu["id"], stu["totalPayable"]
    print(f"payable={payable} student={sid}")

    results, receipts = [], []
    def pay(i):
        s, r = call("POST", f"/students/{sid}/payments",
            {"amount": 1000, "cashierName": f"c{i}"},
            {"Idempotency-Key": str(uuid.uuid4())})
        results.append(s)
        if s in (200, 201): receipts.append(r["receiptNumber"])
    threads = [threading.Thread(target=pay, args=(i,)) for i in range(20)]  # 20 x 1000 vs payable 10000
    [t.start() for t in threads]; [t.join() for t in threads]
    ok = sum(1 for s in results if s in (200, 201))
    over = sum(1 for s in results if s == 422)
    print(f"success={ok} over-due-rejected(422)={over} receipts_unique={len(set(receipts))==len(receipts)} receipts={sorted(receipts)}")
    _, detail = call("GET", f"/students/{sid}")
    print(f"totalPaid={detail['totalPaid']} due={detail['due']}")
    assert ok == 10 and over == 10, "exactly 10 payments must succeed (10 x 1000 = payable)"
    assert detail["totalPaid"] == payable and detail["due"] == 0
    assert len(set(receipts)) == 10
    # Gapless: receipts for this branch are 01 + seq; seqs must be 1..10 in some order
    seqs = sorted(int(r[2:]) for r in receipts)
    assert seqs == list(range(1, 11)), f"gap in receipts: {seqs}"
    print("LOAD TEST PASSED")

if __name__ == "__main__":
    main()
