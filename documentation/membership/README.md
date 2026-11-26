# Membership Documentation

Project: `Membership\BoApi`

Read the relevant document first, then verify against live code before making behavior claims or proposing fixes.

| Doc | Read When | Main Scope |
| --- | --- | --- |
| [membership-renewal-period-rules.md](membership-renewal-period-rules.md) | Renewal dates, expiry drift, valid-from/valid-to rules | Stable renewal period business rules |
| [membership-renew-now-abandoned-checkout.md](membership-renew-now-abandoned-checkout.md) | Manual renew, pending checkout, abandoned checkout | BO/website renew-now checkout flow |
| [membership-pending-timeout-manual-renewal.md](membership-pending-timeout-manual-renewal.md) | Pending manual renewal timeout or cleanup | Timeout eligibility and cleanup behavior |
| [membership-direct-debit-clearance-flag.md](membership-direct-debit-clearance-flag.md) | Direct Debit pending clearance, cancellation, webhook finalization | `AwaitingDirectDebitClearance` behavior |
| [membership-webhook-service.md](membership-webhook-service.md) | Stripe webhook persistence, delayed processing, transaction finalization | `MembershipWebhookService` flow |
| [bo-membership-take-payment-membership.md](bo-membership-take-payment-membership.md) | Back-office membership Stripe checkout payment | `TakePaymentMembership` checkout flow |
| [auto-renewal-debit-job-charge-stripe-for-member.md](auto-renewal-debit-job-charge-stripe-for-member.md) | Auto-renewal debit job, retry state, duplicate charge risk | `ChargeStripeForMember` auto-renewal job |
| [charge-stripe-for-member-first-pass-retry-webhook.md](charge-stripe-for-member-first-pass-retry-webhook.md) | First pass vs retry pass, webhook reconciliation | Retry/webhook interaction around member charges |
| [membership-ticketing-gift-aid-allocation-api.md](membership-ticketing-gift-aid-allocation-api.md) | Membership-side Gift Aid allocation API | Create/get/update/delete allocation behavior |
| [database-tables.md](database-tables.md) | Need to know what a table/column is for, or how tables relate | All 62 tables of `customer` schema, `Logs`, and legacy contexts |

<!-- jira-summaries:start -->
| Task | Status | Doc |
| --- | --- | --- |
| DEP-308 | Researching | [jira-dep-308.md](jira-dep-308.md) |
| DEP-317 | Verifying | [jira-dep-317.md](jira-dep-317.md) |
| DEP-319 | Done | [jira-dep-319.md](jira-dep-319.md) |
| YC-804 | Done | [jira-yc-804.md](jira-yc-804.md) |
| YC-957 | PR pending (UAT job Succeeded) | [jira-yc-957.md](jira-yc-957.md) |
| YS-12213 | PR pending (PR #2269) | [jira-ys-12213.md](jira-ys-12213.md) |
| YS-12474 | Done | [jira-ys-12474.md](jira-ys-12474.md) |
| YS-12481 | PR pending | [jira-ys-12481.md](jira-ys-12481.md) |
| YS-12501 | Proposed | [jira-ys-12501.md](jira-ys-12501.md) |
| YS-12502 | PR pending | [jira-ys-12502.md](jira-ys-12502.md) |
| YS-12503 | Researching | [jira-ys-12503.md](jira-ys-12503.md) |
| YS-12509 | Pushed (PR pending) | [jira-ys-12509.md](jira-ys-12509.md) |
| YS-12529 | In review (PR #2275) | [jira-ys-12529.md](jira-ys-12529.md) |
| YS-12532 | PR #2266 open | [jira-ys-12532.md](jira-ys-12532.md) |
| YS-12540 | PR #2262 open | [jira-ys-12540.md](jira-ys-12540.md) |
| YS-12543 | Researching | [jira-ys-12543.md](jira-ys-12543.md) |
| YS-12545 | PR pending (#2263, #2264) | [jira-ys-12545.md](jira-ys-12545.md) |
| YS-12546 | PR #2270 open (#2267 merged) | [jira-ys-12546.md](jira-ys-12546.md) |
| YS-12552 | In progress (chưa push) | [jira-ys-12552.md](jira-ys-12552.md) |
| YS-12560 | Verifying | [jira-ys-12560.md](jira-ys-12560.md) |
<!-- jira-summaries:end -->

## Related Documentation

- [Workspace docs index](../README.md)
- [Current architecture](../current-architecture.md)
- [Document template](../_template.md)
- [Ticketing Gift Aid sync](../ticketing/ticketing-gift-aid-allocation-sync-overview.md)

