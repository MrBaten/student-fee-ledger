import { useCallback, useEffect, useState } from 'react';
import {
  Branch, Course, DailyCollection, DueRow, Program, StudentDetail, StudentSummary,
  createBranch, createPayment, createProgram, createStudent, getBranches, getDailyCollection,
  getDueReport, getPrograms, getStudent, getStudents, reversePayment, updateCourseFee,
} from './api';
import { calcDiscount, formatDhaka, formatDhakaDate, formatMoney, todayDhaka } from './lib';

type Tab = 'setup' | 'enroll' | 'students' | 'collection' | 'due';
type Id = string | number;

function ErrorBox({ message }: { message: string }) {
  return message ? <div className="error">{message}</div> : null;
}
function NoBranch() {
  return <p className="muted">First create/select a branch</p>;
}
const isActive = (s?: string) => (s || '').toUpperCase().includes('ACTIVE') || !s || s.toUpperCase() === 'RECEIVED';

// ---------- Student Details ----------
function StudentDetails({ studentId, onBack }: { studentId: Id; onBack?: () => void }) {
  const [detail, setDetail] = useState<StudentDetail | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [amount, setAmount] = useState('');
  const [cashier, setCashier] = useState('');
  const [paying, setPaying] = useState(false);
  const [payError, setPayError] = useState('');
  const [reasons, setReasons] = useState<Record<string, string>>({});
  const [reversing, setReversing] = useState<Record<string, boolean>>({});

  const load = useCallback(async () => {
    setLoading(true); setError('');
    try { setDetail(await getStudent(studentId)); }
    catch (e) { setError(e instanceof Error ? e.message : 'Could not load student.'); }
    finally { setLoading(false); }
  }, [studentId]);
  useEffect(() => { load(); }, [load]);

  const courses = detail?.courses || [];
  const totalFee = detail?.totalFee ?? 0;
  const totalDiscount = detail?.totalDiscount ?? 0;
  const totalPayable = detail?.totalPayable ?? 0;
  const totalPaid = detail?.totalPaid ?? 0;
  const due = detail?.due ?? 0;

  async function takeMoney(e: React.FormEvent) {
    e.preventDefault();
    if (paying) return;
    setPayError('');
    const amt = Number(amount);
    if (!amt || amt <= 0) { setPayError('Enter a valid amount.'); return; }
    if (!cashier.trim()) { setPayError('Enter cashier name.'); return; }
    setPaying(true);
    try {
      await createPayment(studentId, amt, cashier.trim());
      setAmount(''); setCashier(''); await load();
    } catch (err) { setPayError(err instanceof Error ? err.message : 'Payment failed. Please try again.'); }
    finally { setPaying(false); }
  }

  async function doReverse(paymentId: Id) {
    const reason = (reasons[String(paymentId)] || '').trim();
    if (!reason) { setPayError('Enter a reason to reverse this payment.'); return; }
    setReversing((p) => ({ ...p, [String(paymentId)]: true })); setPayError('');
    try { await reversePayment(paymentId, reason); await load(); }
    catch (err) { setPayError(err instanceof Error ? err.message : 'Reversal failed. Please try again.'); }
    finally { setReversing((p) => ({ ...p, [String(paymentId)]: false })); }
  }

  if (loading) return <p>Loading...</p>;
  if (error) return <ErrorBox message={error} />;
  if (!detail) return <p className="muted">Student not found.</p>;

  return (
    <div className="card">
      {onBack && <button className="secondary" onClick={onBack} style={{ marginBottom: 12 }}>Back</button>}
      <h3>{detail.name} — {detail.mobile}</h3>
      <p className="muted">Program ID: {detail.programId}</p>
      <table><tbody>
        <tr><th>Course</th><th>Fee (snapshot)</th></tr>
        {courses.map((c, i) => (
          <tr key={i}><td>{c.courseName}</td><td>{formatMoney(c.feeSnapshot)}</td></tr>
        ))}
      </tbody></table>
      <p><b>Total Fee:</b> {formatMoney(totalFee)} &nbsp; <b>Discount:</b> {formatMoney(totalDiscount)} &nbsp; <b>Payable:</b> {formatMoney(totalPayable)} &nbsp; <b>Paid:</b> {formatMoney(totalPaid)} &nbsp; <b>Due:</b> {formatMoney(due)}</p>

      <h3>Payments</h3>
      <table><thead><tr><th>Receipt</th><th>Amount</th><th>Received At</th><th>Cashier</th><th>Status</th><th>Reversed At / Reason</th><th>Action</th></tr></thead>
      <tbody>{(detail.payments || []).map((p) => (
        <tr key={String(p.id)}>
          <td>{p.receiptNumber}</td><td>{formatMoney(p.amount)}</td>
          <td>{formatDhaka(p.receivedAt)}</td><td>{p.cashierName || '-'}</td>
          <td>{p.status}</td><td>{p.reversedAt ? `${formatDhaka(p.reversedAt)} / ${p.reversalReason || ''}` : '-'}</td>
          <td>{isActive(p.status) ? (
            <span style={{ display: 'flex', gap: 6 }}>
              <input placeholder="Reason for reversal" value={reasons[String(p.id)] || ''}
                onChange={(e) => setReasons((r) => ({ ...r, [String(p.id)]: e.target.value }))} />
              <button className="danger" disabled={!!reversing[String(p.id)]} onClick={() => doReverse(p.id)}>
                {reversing[String(p.id)] ? 'Reversing...' : 'Reverse'}</button>
            </span>
          ) : '-'}</td>
        </tr>
      ))}</tbody></table>
      {!(detail.payments || []).length && <p className="muted">No payments yet.</p>}

      <h3>Take Money</h3>
      <ErrorBox message={payError} />
      <form onSubmit={takeMoney} className="row">
        <div className="field"><label>Amount (Tk)</label><input type="number" min="1" step="1" value={amount} onChange={(e) => setAmount(e.target.value)} /></div>
        <div className="field"><label>Cashier Name</label><input value={cashier} onChange={(e) => setCashier(e.target.value)} /></div>
        <button type="submit" disabled={paying}>{paying ? 'Saving...' : 'Take Money'}</button>
      </form>
    </div>
  );
}

// ---------- App ----------
export default function App() {
  const [tab, setTab] = useState<Tab>('setup');
  const [branches, setBranches] = useState<Branch[]>([]);
  const [selectedBranchId, setSelectedBranchId] = useState<string>(() => localStorage.getItem('selectedBranchId') || '');
  const [branchError, setBranchError] = useState('');
  const [programs, setPrograms] = useState<Program[]>([]);
  const [programError, setProgramError] = useState('');

  const loadBranches = useCallback(async () => {
    try { setBranches(await getBranches()); setBranchError(''); }
    catch (e) { setBranchError(e instanceof Error ? e.message : 'Could not load branches.'); }
  }, []);
  const loadPrograms = useCallback(async () => {
    try { setPrograms(await getPrograms()); setProgramError(''); }
    catch (e) { setProgramError(e instanceof Error ? e.message : 'Could not load programs.'); }
  }, []);
  useEffect(() => { loadBranches(); loadPrograms(); }, [loadBranches, loadPrograms]);

  function selectBranch(id: string) {
    setSelectedBranchId(id);
    if (id) localStorage.setItem('selectedBranchId', id); else localStorage.removeItem('selectedBranchId');
  }

  return (
    <>
      <header className="topbar">
        <h1>Student Fee &amp; Due Ledger</h1>
        <label>Branch
          <select value={selectedBranchId} onChange={(e) => selectBranch(e.target.value)}>
            <option value="">Select Branch</option>
            {branches.map((b) => <option key={String(b.id)} value={String(b.id)}>{b.name}</option>)}
          </select>
        </label>
      </header>
      <nav className="tabs">
        {(['setup', 'enroll', 'students', 'collection', 'due'] as Tab[]).map((t) => (
          <button key={t} className={tab === t ? 'active' : ''} onClick={() => setTab(t)}>
            {t === 'setup' ? 'Setup' : t === 'enroll' ? 'Enroll' : t === 'students' ? 'Students' : t === 'collection' ? 'Daily Collection' : 'Due Report'}
          </button>
        ))}
      </nav>
      <main>
        {tab === 'setup' && <Setup programs={programs} onPrograms={loadPrograms} onBranches={loadBranches} branchError={branchError} programError={programError} branches={branches} />}
        {tab === 'enroll' && <Enroll programs={programs} selectedBranchId={selectedBranchId} />}
        {tab === 'students' && <StudentsTab selectedBranchId={selectedBranchId} programs={programs} />}
        {tab === 'collection' && <CollectionTab selectedBranchId={selectedBranchId} />}
        {tab === 'due' && <DueTab selectedBranchId={selectedBranchId} />}
      </main>
    </>
  );
}

// ---------- Setup ----------
function Setup({ programs, onPrograms, onBranches, branchError, programError, branches }:
  { programs: Program[]; onPrograms: () => void; onBranches: () => void; branchError: string; programError: string; branches: Branch[] }) {
  const [branchName, setBranchName] = useState('');
  const [branchMsg, setBranchMsg] = useState('');
  const [programName, setProgramName] = useState('');
  const [rows, setRows] = useState<{ name: string; fee: string }[]>([{ name: '', fee: '' }]);
  const [setupMsg, setSetupMsg] = useState(''); const [setupError, setSetupError] = useState('');
  const [feeEdits, setFeeEdits] = useState<Record<string, string>>({}); const [savingFee, setSavingFee] = useState('');

  async function submitBranch(e: React.FormEvent) {
    e.preventDefault(); setBranchMsg(''); setSetupError('');
    try { await createBranch(branchName.trim()); setBranchName(''); setBranchMsg('Branch created.'); onBranches(); }
    catch (err) { setSetupError(err instanceof Error ? err.message : 'Could not create branch.'); }
  }
  async function submitProgram(e: React.FormEvent) {
    e.preventDefault(); setSetupMsg(''); setSetupError('');
    const courses = rows.filter((r) => r.name.trim()).map((r) => ({ name: r.name.trim(), fee: Number(r.fee) || 0 }));
    if (!programName.trim() || !courses.length) { setSetupError('Enter a program name and at least one course.'); return; }
    try { await createProgram(programName.trim(), courses); setProgramName(''); setRows([{ name: '', fee: '' }]); setSetupMsg('Program created.'); onPrograms(); }
    catch (err) { setSetupError(err instanceof Error ? err.message : 'Could not create program.'); }
  }
  async function saveFee(course: Course) {
    const fee = Number(feeEdits[String(course.id)]);
    if (!fee && fee !== 0) { setSetupError('Enter a valid fee.'); return; }
    setSavingFee(String(course.id)); setSetupError('');
    try { await updateCourseFee(course.id, fee); setSetupMsg('Fee updated.'); onPrograms(); }
    catch (err) { setSetupError(err instanceof Error ? err.message : 'Could not update fee.'); }
    finally { setSavingFee(''); }
  }

  return (<>
    <ErrorBox message={setupError} />
    {branchMsg && <div className="success">{branchMsg}</div>}
    {setupMsg && <div className="success">{setupMsg}</div>}
    <div className="card"><h2>Create Branch</h2><ErrorBox message={branchError} />
      <form onSubmit={submitBranch} className="row">
        <div className="field"><label>Branch Name</label><input value={branchName} onChange={(e) => setBranchName(e.target.value)} required /></div>
        <button type="submit">Create Branch</button>
      </form>
      <ul>{branches.map((b) => <li key={String(b.id)}>{b.name}</li>)}</ul>
    </div>

    <div className="card"><h2>Create Program</h2>
      <form onSubmit={submitProgram}>
        <div className="row"><div className="field"><label>Program Name</label><input value={programName} onChange={(e) => setProgramName(e.target.value)} required /></div></div>
        {rows.map((r, i) => (
          <div className="row" key={i}>
            <div className="field"><label>Course Name</label><input value={r.name} onChange={(e) => setRows(rows.map((x, j) => j === i ? { ...x, name: e.target.value } : x))} /></div>
            <div className="field"><label>Fee (Tk)</label><input type="number" min="0" value={r.fee} onChange={(e) => setRows(rows.map((x, j) => j === i ? { ...x, fee: e.target.value } : x))} /></div>
            <button type="button" className="secondary" onClick={() => setRows(rows.filter((_, j) => j !== i))}>Remove</button>
          </div>
        ))}
        <div className="row"><button type="button" className="secondary" onClick={() => setRows([...rows, { name: '', fee: '' }])}>+ Add Course</button><button type="submit">Create Program</button></div>
      </form>
    </div>

    <div className="card"><h2>Programs &amp; Courses</h2><ErrorBox message={programError} />
      {programs.map((p) => (
        <div key={String(p.id)}><h3>{p.name}</h3>
          <table><thead><tr><th>Course</th><th>Fee</th><th>Change Fee</th></tr></thead><tbody>
            {(p.courses || []).map((c) => (
              <tr key={String(c.id)}><td>{c.name}</td><td>{formatMoney(c.currentFee)}</td><td>
                <span style={{ display: 'flex', gap: 6 }}>
                  <input type="number" min="0" placeholder={String(c.currentFee)} value={feeEdits[String(c.id)] ?? ''}
                    onChange={(e) => setFeeEdits((f) => ({ ...f, [String(c.id)]: e.target.value }))} />
                  <button disabled={savingFee === String(c.id)} onClick={() => saveFee(c)}>{savingFee === String(c.id) ? 'Saving...' : 'Save'}</button>
                </span></td></tr>
            ))}
          </tbody></table>
        </div>
      ))}
      {!programs.length && <p className="muted">No programs yet.</p>}
    </div>
  </>);
}

// ---------- Enroll ----------
function Enroll({ programs, selectedBranchId }: { programs: Program[]; selectedBranchId: string }) {
  const [name, setName] = useState(''); const [mobile, setMobile] = useState('');
  const [programId, setProgramId] = useState(''); const [checked, setChecked] = useState<Id[]>([]);
  const [discount, setDiscount] = useState('0'); const [initialPayment, setInitialPayment] = useState('');
  const [cashier, setCashier] = useState(''); const [error, setError] = useState('');
  const [saving, setSaving] = useState(false); const [createdId, setCreatedId] = useState<Id | null>(null);
  const [receipt, setReceipt] = useState('');

  const program = programs.find((p) => String(p.id) === programId);
  const totalFee = (program?.courses || []).filter((c) => checked.includes(c.id)).reduce((s, c) => s + c.currentFee, 0);
  const discountAmt = calcDiscount(totalFee, Number(discount) || 0);
  const payable = totalFee - discountAmt;

  function toggleCourse(id: Id) { setChecked((c) => c.includes(id) ? c.filter((x) => x !== id) : [...c, id]); }

  async function submit(e: React.FormEvent) {
    e.preventDefault(); setError(''); setReceipt('');
    if (!selectedBranchId) { setError('First create/select a branch'); return; }
    if (!programId || !checked.length) { setError('Select a program and at least one course.'); return; }
    setSaving(true);
    try {
      const payload: Parameters<typeof createStudent>[0] = {
        branchId: selectedBranchId, programId, name: name.trim(), mobile: mobile.trim(),
        discountPercent: Number(discount) || 0, courseIds: checked,
        ...(initialPayment ? { initialPaymentAmount: Number(initialPayment), initialPaymentIdempotencyKey: crypto.randomUUID() } : {}),
        ...(cashier.trim() ? { initialPaymentCashierName: cashier.trim() } : {}),
      };
      const created = await createStudent(payload);
      setCreatedId(created?.id ?? null);
      setReceipt(`Enrolled. Payable: ${formatMoney(payable)}. Fee ${formatMoney(totalFee)}, Discount ${formatMoney(discountAmt)}.`);
      setName(''); setMobile(''); setProgramId(''); setChecked([]); setDiscount('0'); setInitialPayment(''); setCashier('');
    } catch (err) { setError(err instanceof Error ? err.message : 'Could not enroll student.'); }
    finally { setSaving(false); }
  }

  if (!selectedBranchId) return <NoBranch />;
  return (<>
    <ErrorBox message={error} />{receipt && <div className="success">{receipt}</div>}
    <div className="card"><h2>Enroll Student</h2>
      <form onSubmit={submit}>
        <div className="row">
          <div className="field"><label>Student Name</label><input value={name} onChange={(e) => setName(e.target.value)} required /></div>
          <div className="field"><label>Mobile</label><input value={mobile} onChange={(e) => setMobile(e.target.value)} required /></div>
          <div className="field"><label>Program</label>
            <select value={programId} onChange={(e) => { setProgramId(e.target.value); setChecked([]); }} required>
              <option value="">Select Program</option>{programs.map((p) => <option key={String(p.id)} value={String(p.id)}>{p.name}</option>)}
            </select></div>
          <div className="field"><label>Discount %</label><input type="number" min="0" max="100" value={discount} onChange={(e) => setDiscount(e.target.value)} /></div>
        </div>
        {program && <div className="field"><label>Courses</label>{program.courses.map((c) => (
          <label key={String(c.id)} style={{ fontWeight: 'normal' }}><input type="checkbox" checked={checked.includes(c.id)} onChange={() => toggleCourse(c.id)} /> {c.name} — {formatMoney(c.currentFee)}</label>
        ))}</div>}
        <div className="row">
          <div className="field"><label>Initial Payment (Tk, optional)</label><input type="number" min="0" value={initialPayment} onChange={(e) => setInitialPayment(e.target.value)} /></div>
          <div className="field"><label>Cashier Name</label><input value={cashier} onChange={(e) => setCashier(e.target.value)} /></div>
        </div>
        <div className="preview"><div>Total Fee<b>{formatMoney(totalFee)}</b></div><div>Discount<b>{formatMoney(discountAmt)}</b></div><div>Payable<b>{formatMoney(payable)}</b></div></div>
        <div className="row" style={{ marginTop: 12 }}><button type="submit" disabled={saving}>{saving ? 'Saving...' : 'Enroll Student'}</button></div>
      </form>
    </div>
    {createdId && <StudentDetails studentId={createdId} />}
  </>);
}

// ---------- Students ----------
function StudentsTab({ selectedBranchId, programs }: { selectedBranchId: string; programs: Program[] }) {
  const programName = (id: Id) => programs.find((p) => p.id === id)?.name || '-';
  const [search, setSearch] = useState(''); const [list, setList] = useState<StudentSummary[]>([]);
  const [loading, setLoading] = useState(false); const [error, setError] = useState('');
  const [viewId, setViewId] = useState<Id | null>(null);

  const load = useCallback(async (q: string) => {
    if (!selectedBranchId) return;
    setLoading(true); setError('');
    try { setList(await getStudents(q, selectedBranchId)); }
    catch (e) { setError(e instanceof Error ? e.message : 'Could not load students.'); }
    finally { setLoading(false); }
  }, [selectedBranchId]);
  useEffect(() => { load(''); }, [load]);

  if (!selectedBranchId) return <NoBranch />;
  if (viewId) return <StudentDetails studentId={viewId} onBack={() => setViewId(null)} />;

  return (<div className="card"><h2>Students</h2><ErrorBox message={error} />
    <form className="row" onSubmit={(e) => { e.preventDefault(); load(search); }}>
      <div className="field"><label>Search by Name / Mobile</label><input value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Name or mobile" /></div>
      <button type="submit">Search</button>
    </form>
    {loading ? <p>Loading...</p> : (
      <table><thead><tr><th>Name</th><th>Mobile</th><th>Program</th><th>Total Payable</th><th>Total Paid</th><th>Due</th><th></th></tr></thead>
      <tbody>{list.map((s) => (
        <tr key={String(s.id)}><td>{s.name}</td><td>{s.mobile}</td><td>{programName(s.programId)}</td>
        <td>{formatMoney(s.totalPayable)}</td><td>{formatMoney(s.totalPaid)}</td><td>{formatMoney(s.due)}</td>
        <td><button onClick={() => setViewId(s.id)}>View</button></td></tr>
      ))}</tbody></table>
    )}
    {!loading && !list.length && <p className="muted">No students found.</p>}
  </div>);
}

// ---------- Daily Collection ----------
function CollectionTab({ selectedBranchId }: { selectedBranchId: string }) {
  const [date, setDate] = useState(todayDhaka());
  const [data, setData] = useState<DailyCollection | null>(null);
  const [loading, setLoading] = useState(false); const [error, setError] = useState('');

  const load = useCallback(async () => {
    if (!selectedBranchId) return;
    setLoading(true); setError('');
    try { setData(await getDailyCollection(selectedBranchId, date)); }
    catch (e) { setError(e instanceof Error ? e.message : 'Could not load collection.'); }
    finally { setLoading(false); }
  }, [selectedBranchId, date]);
  useEffect(() => { load(); }, [load]);

  if (!selectedBranchId) return <NoBranch />;
  const payments = data?.paymentsReceived || [];
  const reversed = data?.reversals || [];
  const totalReceived = data?.totalReceived ?? 0; const totalReversed = data?.totalReversed ?? 0;
  const net = data?.net ?? totalReceived - totalReversed;

  return (<div className="card"><h2>Daily Collection — {formatDhakaDate(date)}</h2><ErrorBox message={error} />
    <div className="row"><div className="field"><label>Date</label><input type="date" value={date} onChange={(e) => setDate(e.target.value)} /></div><button onClick={load}>Load</button></div>
    {loading ? <p>Loading...</p> : data ? <>
      <div className="preview"><div>Total Received<b>{formatMoney(totalReceived)}</b></div><div>Total Reversed<b>{formatMoney(totalReversed)}</b></div><div>Net<b>{formatMoney(net)}</b></div><div>Received Count<b>{data.receivedCount}</b></div><div>Reversed Count<b>{data.reversedCount}</b></div></div>
      <h3>Received</h3>
      <table><thead><tr><th>Receipt</th><th>Amount</th><th>Received At</th><th>Cashier</th><th>Status</th></tr></thead>
      <tbody>{payments.map((p) => <tr key={String(p.id)}><td>{p.receiptNumber}</td><td>{formatMoney(p.amount)}</td><td>{formatDhaka(p.receivedAt)}</td><td>{p.cashierName || '-'}</td><td>{p.status}</td></tr>)}</tbody></table>
      {!!reversed?.length && <><h3>Reversed</h3>
      <table><thead><tr><th>Receipt</th><th>Amount</th><th>Reversed At</th><th>Reason</th></tr></thead>
      <tbody>{reversed.map((p) => <tr key={String(p.id)}><td>{p.receiptNumber}</td><td>{formatMoney(p.amount)}</td><td>{formatDhaka(p.reversedAt)}</td><td>{p.reversalReason || '-'}</td></tr>)}</tbody></table></>}
    </> : <p className="muted">No data for this date.</p>}
  </div>);
}

// ---------- Due Report (grouped by program, as backend returns) ----------
function DueTab({ selectedBranchId }: { selectedBranchId: string }) {
  const [rows, setRows] = useState<DueRow[]>([]); const [loading, setLoading] = useState(false); const [error, setError] = useState('');
  useEffect(() => {
    if (!selectedBranchId) return;
    setLoading(true); setError('');
    getDueReport(selectedBranchId).then(setRows)
      .catch((e) => setError(e instanceof Error ? e.message : 'Could not load due report.'))
      .finally(() => setLoading(false));
  }, [selectedBranchId]);

  const totalDue = rows.reduce((s, r) => s + r.totalDue, 0);
  if (!selectedBranchId) return <NoBranch />;
  return (<div className="card"><h2>Due Report</h2><ErrorBox message={error} />
    {loading ? <p>Loading...</p> : (<>
      <p><b>Total Due:</b> {formatMoney(totalDue)}</p>
      <table><thead><tr><th>Program</th><th>Students</th><th>Total Payable</th><th>Total Paid</th><th>Total Due</th></tr></thead>
      <tbody>{rows.map((r) => (
        <tr key={r.programId}><td>{r.programName}</td><td>{r.studentCount}</td><td>{formatMoney(r.totalPayable)}</td><td>{formatMoney(r.totalPaid)}</td><td>{formatMoney(r.totalDue)}</td></tr>
      ))}</tbody></table>
      {!rows.length && <p className="muted">No dues. Everyone is paid up.</p>}
    </>)}
  </div>);
}
