// Esquemas de pago de la Barbería Demo desde el día 1 del mes (lo usa scripts/restablecer-demo.sh):
// Laura y Mateo con 40 % de comisión; Esteban con base de $ 1.000.000 más 10 %.
// Uso (desde backend/, API en 7122): node scripts/esquemas-demo.mjs [yyyy-MM-dd]
process.env.NODE_TLS_REJECT_UNAUTHORIZED = '0';
const API = process.env.TURNOS_API ?? 'https://localhost:7122/api';
const PASSWORD = 'Demo1234*';

async function call(method, path, body, token) {
  const res = await fetch(API + path, {
    method,
    headers: { 'Content-Type': 'application/json', ...(token && { Authorization: `Bearer ${token}` }) },
    body: body ? JSON.stringify(body) : undefined
  });
  const text = await res.text();
  if (!res.ok) throw new Error(`${method} ${path} → ${res.status}: ${text}`);
  try { return JSON.parse(text); } catch { return text; }
}

const hoy = new Date();
const desde = process.argv[2] ?? `${hoy.getFullYear()}-${String(hoy.getMonth() + 1).padStart(2, '0')}-01`;
const { token } = await call('POST', '/Auth/login', { email: 'owner@demo.com', password: PASSWORD });
const esquemas = {
  'Laura': { baseMonthly: 0, scheme: 'Commission', commissionPct: 40 },
  'Mateo': { baseMonthly: 0, scheme: 'Commission', commissionPct: 40 },
  'Esteban': { baseMonthly: 1000000, scheme: 'Commission', commissionPct: 10 }
};
for (const u of await call('GET', '/users', null, token)) {
  const k = Object.keys(esquemas).find(n => u.name.startsWith(n));
  if (!k) continue;
  await call('PUT', `/accounting/workers/${u.userId}/pay-profile`, { ...esquemas[k], tiers: [], serviceRates: [], validFrom: desde }, token);
  console.log(`Esquema de ${u.name} desde ${desde}`);
}
