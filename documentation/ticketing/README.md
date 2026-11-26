# Ticketing Documentation

Project: `Ticketing\BoApi`

Read the relevant document first, then verify against live code before making behavior claims or proposing fixes.

| Doc | Read When | Main Scope |
| --- | --- | --- |
| [ticketing-deposit-payment-timeout-overview.md](ticketing-deposit-payment-timeout-overview.md) | Deposit payment timeout at a high level | Timeout behavior and configuration |
| [ticketing-deposit-payment-timeout-job.md](ticketing-deposit-payment-timeout-job.md) | Hangfire/background timeout job behavior | Deposit timeout job details |
| [ticketing-deposit-payment-link-generation.md](ticketing-deposit-payment-link-generation.md) | Deposit payment links in emails or request payment flow | Link creation and email scheduling |
| [ticketing-gift-aid-allocation-sync-overview.md](ticketing-gift-aid-allocation-sync-overview.md) | End-to-end Ticketing to Membership Gift Aid sync | Payment/amendment/refund/cancel sync flow |
| [ticketing-gift-aid-allocation-caller-rules.md](ticketing-gift-aid-allocation-caller-rules.md) | Ticketing caller-side conditions for Gift Aid sync | `SyncTicketingGiftAidAllocation(...)` caller rules |

<!-- jira-summaries:start -->
| Task | Status | Doc |
| --- | --- | --- |
| RAIL-1615 | Proposed | [jira-rail-1615.md](jira-rail-1615.md) |
| RAIL-1617 | Done | [jira-rail-1617.md](jira-rail-1617.md) |
| RAIL-1620 | Done | [jira-rail-1620.md](jira-rail-1620.md) |
| YS-10146 | PR pending | [jira-ys-10146.md](jira-ys-10146.md) |
| YS-11253 | PR pending | [jira-ys-11253.md](jira-ys-11253.md) |
| YT-2559 | Implementing (chờ chạy migration drop trên UAT) | [jira-yt-2559.md](jira-yt-2559.md) |
| YT-2609 | Implementing | [jira-yt-2609.md](jira-yt-2609.md) |
| YT-2610 | Verifying | [jira-yt-2610.md](jira-yt-2610.md) |
| YT-2612 | PR created | [jira-yt-2612.md](jira-yt-2612.md) |
<!-- jira-summaries:end -->

## Related Documentation

- [Workspace docs index](../README.md)
- [Current architecture](../current-architecture.md)
- [Document template](../_template.md)
- [Membership Gift Aid allocation API](../membership/membership-ticketing-gift-aid-allocation-api.md)

