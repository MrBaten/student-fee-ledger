// Dhaka date helpers + discount. Always use these, never local timezone.

export function formatDhaka(value: string | Date | null | undefined): string {
  if (!value) return '-';
  const date = value instanceof Date ? value : new Date(value);
  if (isNaN(date.getTime())) return '-';
  return new Intl.DateTimeFormat('en-GB', {
    timeZone: 'Asia/Dhaka',
    day: '2-digit',
    month: 'short',
    year: 'numeric',
    hour: '2-digit',
    minute: '2-digit',
  }).format(date);
}

export function formatDhakaDate(value: string | Date | null | undefined): string {
  if (!value) return '-';
  const date = value instanceof Date ? value : new Date(value);
  if (isNaN(date.getTime())) return '-';
  return new Intl.DateTimeFormat('en-GB', {
    timeZone: 'Asia/Dhaka',
    day: '2-digit',
    month: 'short',
    year: 'numeric',
  }).format(date);
}

// Today in Asia/Dhaka as YYYY-MM-DD, for <input type="date">.
export function todayDhaka(): string {
  const parts = new Intl.DateTimeFormat('en-GB', {
    timeZone: 'Asia/Dhaka',
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
  }).formatToParts(new Date());
  const get = (t: string) => parts.find((p) => p.type === t)?.value || '';
  return `${get('year')}-${get('month')}-${get('day')}`;
}

// Discount: round half up. Spec: Math.floor(x + 0.5)
export function calcDiscount(totalFee: number, discountPercent: number): number {
  return Math.floor((totalFee * discountPercent) / 100 + 0.5);
}

export function formatMoney(amount: number | null | undefined): string {
  if (amount == null || isNaN(Number(amount))) return 'Tk 0';
  return `Tk ${Number(amount).toLocaleString('en-GB')}`;
}
