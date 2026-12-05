# Gemini research pass (Gemini-sourced, NOT yet verified by us)

Date: 2026-12-05. Source: the owner pasted Gemini's answer to the seven verification questions. Every model id, price, quota and API shape below is Gemini's claim. Nothing was checked against Google's docs, and nothing here is wired in. It feeds the **Gemini adapter stage** (last in the build sequence) and needs the owner's approval first. The no-paid-or-metered-services rule stays in force until then.

## Claimed plug-in points (all optional, none replaces Groq default or offline fallback)
| Stage | Claimed Gemini option |
|---|---|
| Raw capture | optional `gemini-3.5-transcribe` (unary, REST) for multi-speaker or heavy jargon only |
| Raw save | untouched; must run before any rewrite |
| Rewrite and grounding | `gemini-3.5-flash-lite` (fast, structured JSON, Search/Maps grounding) or `gemini-4-hydrogen` (heavy coding prompts) |
| Logi selection voice edit | `gemini-3.5-transcribe-live` over WebSocket, selected text as `source_text` (up to 64 KiB, `mode: SMART` only) |
| UIA gate and insertion | untouched; protected fields block every outbound call |

## Claimed API facts
- Interactions API `POST /v1beta/interactions` with header `x-goog-api-key`. **Default `store: true` keeps paid-tier requests 55 days; always send `"store": false`.** No Batch, no explicit caching there.
- Legacy `models/{model}:generateContent` and `:streamGenerateContent` remain; batch is `:batchGenerateContent`.
- Live: WebSocket `BidiGenerateContent`, raw 16-bit 16 kHz little-endian PCM, base64. The pasted URL puts the key in a query string: prefer a header if the API allows it, and never log the URL.
- Inline audio up to 20 MB per request; the Files API stores 48 h, so keep clips inline.
- Transcribe: `VERBATIM` and `SMART` modes, vocabulary up to 1,000 terms, diarization and word timestamps only on unary and not with vocabulary, live sessions max 10 min.
- Claimed prices (paid, per 1M tokens): flash-lite $0.30 in / $2.50 out; transcribe unary $2 / $12 (about $0.005/min); transcribe-live $3.50 / $21 (about $0.009/min); hydrogen $1.50 / $7.50. Search grounding: 5,000 free per month, then $14 per 1,000.
- Interactive RPM, TPM and RPD are not published for these models; read them in AI Studio.
- Billing: prepaid with a $5 minimum, project spend caps, Tier 1 cap $250/month and $10 per rolling 10 min. **Prepay at $0 returns HTTP 402; rate or quota returns 429.** Paid tier says data is not used to improve products; free tier says it is.
- Stability, deprecations and date-bound prices (for example `gemini-4-argon` deprecating 2026-12-15) are noted by Gemini; preview versus stable status was not separated clearly.
- Gemini says it did not pull exact batch and flex output prices for flash-lite.

## Rules this adds to our interfaces (apply now, behind an interface)
1. Treat 402 and 429 as an immediate silent fallback to Groq, then offline Whisper. Never retry 402. Our `RetryPolicy` classification must mark 402 non-retryable and 429 fallback-worthy.
2. Always `store:false`, inline audio only, paid-tier key only, key from Spawning Pool (never in repo or logs).
3. `source_text` editing only on text already captured (Storm Lens selection); a voice edit makes a derived version and never overwrites raw.
4. Never call Gemini on protected fields or with unmasked clipboard; the existing mask and cap apply, and the cap meter counts Gemini spend like any provider.
5. Do not run SMART mode on live mic audio as the primary capture: it would skip the verbatim raw-first save.

## To verify before wiring (the focused pass)
Model ids and their stable versus preview status, the exact request and response shapes (especially `source_text`), `store:false` behavior, current prices and quotas, what happens at the spend cap, that auto-reload can stay off, and paid-tier data terms. Check against Google's own docs, not another model's summary.
