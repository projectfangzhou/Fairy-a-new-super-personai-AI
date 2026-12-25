// Supabase free-tier keep-alive for FairyAI.
//
// A Cloudflare Worker Cron Trigger calls a few public Supabase endpoints a few
// times per day. The publishable key below is browser-safe (it is already
// shipped in site/app.js) and is NOT the service_role / sb_secret key.
//
// Schedule lives in wrangler.jsonc -> triggers.crons.
// Last run is stored in KV so GET / on the workers.dev URL can report it.

const CHECKS = [
  { name: 'auth-settings', path: '/auth/v1/settings' },
  { name: 'auth-health', path: '/auth/v1/health' },
  { name: 'storage-version', path: '/storage/v1/version' },
];

async function runChecks(env) {
  const startedAt = new Date().toISOString();
  const results = [];
  for (const check of CHECKS) {
    const t0 = Date.now();
    let status = 0;
    let ok = false;
    let error = null;
    try {
      const res = await fetch(`${env.SUPABASE_URL}${check.path}`, {
        method: 'GET',
        headers: {
          apikey: env.SUPABASE_PUBLISHABLE_KEY,
          Accept: 'application/json',
        },
        signal: AbortSignal.timeout(15000),
      });
      status = res.status;
      ok = res.ok;
      await res.arrayBuffer();
    } catch (e) {
      error = String((e && e.message) || e);
    }
    results.push({ name: check.name, ok, status, ms: Date.now() - t0, error });
  }

  const record = {
    at: startedAt,
    trigger: 'cron',
    ok: results.every((r) => r.ok),
    results,
  };
  await env.FAIRYAI_KEEPALIVE.put('last-run', JSON.stringify(record));
  return record;
}

export default {
  async scheduled(controller, env, ctx) {
    ctx.waitUntil(runChecks(env));
  },

  async fetch(request, env) {
    const url = new URL(request.url);
    if (request.method !== 'GET' || url.pathname !== '/') {
      return new Response('Not Found', { status: 404 });
    }

    let lastRun = null;
    try {
      const raw = await env.FAIRYAI_KEEPALIVE.get('last-run');
      if (raw) lastRun = JSON.parse(raw);
    } catch (e) {
      return Response.json(
        { worker: 'fairyai-supabase-keepalive', error: String((e && e.message) || e) },
        { status: 500, headers: { 'cache-control': 'no-store' } },
      );
    }

    return Response.json(
      {
        worker: 'fairyai-supabase-keepalive',
        schedule: '0 */6 * * * (UTC, 4 requests to Supabase per day)',
        lastRun,
      },
      { headers: { 'cache-control': 'no-store' } },
    );
  },
};
