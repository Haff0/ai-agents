# Cấu trúc thư mục workspace `Claude` (dạng cây từ trên xuống)

Sinh ngày 2026-11-06 từ `C:\Users\user\source\repos\Claude`, tối đa 3 cấp thư mục.

Chỉ hiển thị thư mục; file ở thư mục gốc gom vào một nút. Bỏ qua: `node_modules`, `.git`, `bin`, `obj`, `.vs`.
Sơ đồ là Mermaid (`flowchart TD`): cần trình xem markdown hỗ trợ Mermaid (GitHub, VS Code có extension, Bitbucket có thể không hiển thị).

```mermaid
flowchart TD
    root["Claude/"]
    n1[".agents/"]
    root --> n1
    n2["artifacts/"]
    n1 --> n2
    n3["skills/"]
    n1 --> n3
    n4["backend-workstream-executor/"]
    n3 --> n4
    n5["cli-runner-dev/"]
    n3 --> n5
    n6["complexity-triage/"]
    n3 --> n6
    n7["csharp-coding-standards/"]
    n3 --> n7
    n8["docs-author/"]
    n3 --> n8
    n9["eng-director/"]
    n3 --> n9
    n10["engineering-director/"]
    n3 --> n10
    n11["git-conventions/"]
    n3 --> n11
    n12["jira-reply-comment/"]
    n3 --> n12
    n13["jira-task/"]
    n3 --> n13
    n14["package-reviewer/"]
    n3 --> n14
    n15["plan-author/"]
    n3 --> n15
    n16["plan-task/"]
    n3 --> n16
    n17["postman-collection-item-runner/"]
    n3 --> n17
    n18["task-workflow/"]
    n3 --> n18
    n19["work-package-executor/"]
    n3 --> n19
    n20["workflows/"]
    n1 --> n20
    n21[".claude/"]
    root --> n21
    n22["routines/"]
    n21 --> n22
    n23["cleanup-worktree-weekday/"]
    n22 --> n23
    n24["daily-lessons-distill/"]
    n22 --> n24
    n25["summarize-jira-tasks-to-docs/"]
    n22 --> n25
    n26["skills/"]
    n21 --> n26
    n27["backend-workstream-executor/"]
    n26 --> n27
    n28["cli-runner-dev/"]
    n26 --> n28
    n29["complexity-triage/"]
    n26 --> n29
    n30["csharp-coding-standards/"]
    n26 --> n30
    n31["docs-author/"]
    n26 --> n31
    n32["eng-director/"]
    n26 --> n32
    n33["engineering-director/"]
    n26 --> n33
    n34["git-conventions/"]
    n26 --> n34
    n35["jira-reply-comment/"]
    n26 --> n35
    n36["jira-task/"]
    n26 --> n36
    n37["package-reviewer/"]
    n26 --> n37
    n38["plan-author/"]
    n26 --> n38
    n39["plan-task/"]
    n26 --> n39
    n40["postman-collection-item-runner/"]
    n26 --> n40
    n41["read-aloud/"]
    n26 --> n41
    n42["task-workflow/"]
    n26 --> n42
    n43["work-package-executor/"]
    n26 --> n43
    n44["worktrees/"]
    n21 --> n44
    n45["docs-rocketchat-flow/"]
    n44 --> n45
    n46["docs-rocketchat-ps1/"]
    n44 --> n46
    n47["plan-rocketchat-cli-http/"]
    n44 --> n47
    n48[".config/"]
    root --> n48
    n49[".cursor/"]
    root --> n49
    n50["rules/"]
    n49 --> n50
    n51[".github/"]
    root --> n51
    n52["skills/"]
    n51 --> n52
    n53["backend-workstream-executor/"]
    n52 --> n53
    n54["cli-runner-dev/"]
    n52 --> n54
    n55["complexity-triage/"]
    n52 --> n55
    n56["csharp-coding-standards/"]
    n52 --> n56
    n57["docs-author/"]
    n52 --> n57
    n58["eng-director/"]
    n52 --> n58
    n59["engineering-director/"]
    n52 --> n59
    n60["git-conventions/"]
    n52 --> n60
    n61["jira-reply-comment/"]
    n52 --> n61
    n62["jira-task/"]
    n52 --> n62
    n63["package-reviewer/"]
    n52 --> n63
    n64["plan-author/"]
    n52 --> n64
    n65["plan-task/"]
    n52 --> n65
    n66["postman-collection-item-runner/"]
    n52 --> n66
    n67["task-workflow/"]
    n52 --> n67
    n68["work-package-executor/"]
    n52 --> n68
    n69["workflows/"]
    n51 --> n69
    n70[".opencode/"]
    root --> n70
    n71["skills/"]
    n70 --> n71
    n72["backend-workstream-executor/"]
    n71 --> n72
    n73["cli-runner-dev/"]
    n71 --> n73
    n74["complexity-triage/"]
    n71 --> n74
    n75["csharp-coding-standards/"]
    n71 --> n75
    n76["docs-author/"]
    n71 --> n76
    n77["eng-director/"]
    n71 --> n77
    n78["engineering-director/"]
    n71 --> n78
    n79["git-conventions/"]
    n71 --> n79
    n80["jira-reply-comment/"]
    n71 --> n80
    n81["jira-task/"]
    n71 --> n81
    n82["package-reviewer/"]
    n71 --> n82
    n83["plan-author/"]
    n71 --> n83
    n84["plan-task/"]
    n71 --> n84
    n85["postman-collection-item-runner/"]
    n71 --> n85
    n86["task-workflow/"]
    n71 --> n86
    n87["work-package-executor/"]
    n71 --> n87
    n88[".vscode/"]
    root --> n88
    n89["ai/"]
    root --> n89
    n90["hooks/"]
    n89 --> n90
    n91["rules/"]
    n89 --> n91
    n92["skills/"]
    n89 --> n92
    n93["backend-workstream-executor/"]
    n92 --> n93
    n94["cli-runner-dev/"]
    n92 --> n94
    n95["complexity-triage/"]
    n92 --> n95
    n96["csharp-coding-standards/"]
    n92 --> n96
    n97["docs-author/"]
    n92 --> n97
    n98["eng-director/"]
    n92 --> n98
    n99["engineering-director/"]
    n92 --> n99
    n100["git-conventions/"]
    n92 --> n100
    n101["jira-reply-comment/"]
    n92 --> n101
    n102["jira-task/"]
    n92 --> n102
    n103["package-reviewer/"]
    n92 --> n103
    n104["plan-author/"]
    n92 --> n104
    n105["plan-task/"]
    n92 --> n105
    n106["postman-collection-item-runner/"]
    n92 --> n106
    n107["read-aloud/"]
    n92 --> n107
    n108["task-workflow/"]
    n92 --> n108
    n109["work-package-executor/"]
    n92 --> n109
    n110["tools/"]
    n89 --> n110
    n111["laya/"]
    n110 --> n111
    n112["wezterm/"]
    n110 --> n112
    n113["docs/"]
    root --> n113
    n114["jira-tasks/"]
    n113 --> n114
    n115["jt-Membership/"]
    n114 --> n115
    n116["documentation/"]
    root --> n116
    n117[".obsidian/"]
    n116 --> n117
    n118["snippets/"]
    n117 --> n118
    n119["themes/"]
    n117 --> n119
    n120[".vscode/"]
    n116 --> n120
    n121["diagram/"]
    n116 --> n121
    n122["code-flow/"]
    n121 --> n122
    n123["ECR/"]
    n116 --> n123
    n124[".obsidian/"]
    n123 --> n124
    n125["ecr-docs/"]
    n116 --> n125
    n126[".obsidian/"]
    n125 --> n126
    n127["engineering-director/"]
    n116 --> n127
    n128["awc-uat-customer-database-cleanup/"]
    n127 --> n128
    n129["dep-308/"]
    n127 --> n129
    n130["yt-2597/"]
    n127 --> n130
    n131["feature/"]
    n116 --> n131
    n132["jira-tasks/"]
    n116 --> n132
    n133["_cleanup-backup/"]
    n132 --> n133
    n134["_template/"]
    n132 --> n134
    n135["jt-Membership/"]
    n132 --> n135
    n136["jt-Stock/"]
    n132 --> n136
    n137["jt-Ticketing/"]
    n132 --> n137
    n138["lessons/"]
    n116 --> n138
    n139["local-deployment/"]
    n116 --> n139
    n140["membership/"]
    n116 --> n140
    n141["openapi/"]
    n116 --> n141
    n142["plan-tasks/"]
    n116 --> n142
    n143["plans/"]
    n116 --> n143
    n144["runbook/"]
    n116 --> n144
    n145["stock/"]
    n116 --> n145
    n146["temp/"]
    n116 --> n146
    n147["test-queue/"]
    n116 --> n147
    n148["ticketing/"]
    n116 --> n148
    n149["Membership/"]
    root --> n149
    n150[".vscode/"]
    n149 --> n150
    n151["BoApi/"]
    n149 --> n151
    n152["BoApi/"]
    n151 --> n152
    n153["Common/"]
    n151 --> n153
    n154["DTOs/"]
    n151 --> n154
    n155["Entities/"]
    n151 --> n155
    n156["Infrastructure/"]
    n151 --> n156
    n157["Repositories/"]
    n151 --> n157
    n158["Services/"]
    n151 --> n158
    n159["Scripts/"]
    n149 --> n159
    n160["Script/"]
    root --> n160
    n161["Sql/"]
    root --> n161
    n162["Analysis/"]
    n161 --> n162
    n163["base-ecr/"]
    n161 --> n163
    n164["Auto Renewal/"]
    n163 --> n164
    n165["BackupDatabase/"]
    n163 --> n165
    n166["base/"]
    n163 --> n166
    n167["Check-job/"]
    n163 --> n167
    n168["CheckPerfomance/"]
    n163 --> n168
    n169["Main/"]
    n163 --> n169
    n170["Scripts/"]
    n163 --> n170
    n171["update/"]
    n163 --> n171
    n172["Stock/"]
    root --> n172
    n173["BoApi/"]
    n172 --> n173
    n174["BoApi/"]
    n173 --> n174
    n175["Common/"]
    n173 --> n175
    n176["DTOs/"]
    n173 --> n176
    n177["Entities/"]
    n173 --> n177
    n178["Infrastructure/"]
    n173 --> n178
    n179["Repositories/"]
    n173 --> n179
    n180["Services/"]
    n173 --> n180
    n181["Test/"]
    root --> n181
    n182[".vscode/"]
    n181 --> n182
    n183["membership/"]
    n181 --> n183
    n184["AppleWalletPackageName.Tests/"]
    n183 --> n184
    n185["JointUpgradeAttributes.Tests/"]
    n183 --> n185
    n186["StripeCustomerEmail.Tests/"]
    n183 --> n186
    n187["Ys12502UpgradeCustomerType/"]
    n183 --> n187
    n188["Ys12509JointOnHold/"]
    n183 --> n188
    n189["Ys12527DirectDebitChangeSession/"]
    n183 --> n189
    n190["Ys12528CompleteDdUpdate/"]
    n183 --> n190
    n191["Ys12532DirectDebitDetails/"]
    n183 --> n191
    n192["PostmanTest/"]
    n181 --> n192
    n193[".vscode/"]
    n192 --> n193
    n194["postman/"]
    n192 --> n194
    n195["PostmanPlaywrightRunner/"]
    n192 --> n195
    n196["stock/"]
    n181 --> n196
    n197["Rail1627LocalizationCrud/"]
    n196 --> n197
    n198["StockMockData/"]
    n196 --> n198
    n199["ticketing/"]
    n181 --> n199
    n200["GiftAidRegression/"]
    n199 --> n200
    n201["Ys11253ProductDurationSlots/"]
    n199 --> n201
    n202["Ticketing/"]
    root --> n202
    n203[".vscode/"]
    n202 --> n203
    n204["BoApi/"]
    n202 --> n204
    n205["BoApi/"]
    n204 --> n205
    n206["Common/"]
    n204 --> n206
    n207["DTOs/"]
    n204 --> n207
    n208["Entities/"]
    n204 --> n208
    n209["Infrastructure/"]
    n204 --> n209
    n210["Repositories/"]
    n204 --> n210
    n211["Services/"]
    n204 --> n211
    n212["Tests/"]
    n204 --> n212
    n213["Scripts/"]
    n202 --> n213
    n214["worktree/"]
    root --> n214
    n215["wt-Membership/"]
    n214 --> n215
    n216["DEP-308-membership-prelive/"]
    n215 --> n216
    n217["DEP-317-membership/"]
    n215 --> n217
    n218["DEP-317-membership-uat/"]
    n215 --> n218
    n219["serilog-mask-password/"]
    n215 --> n219
    n220["test-pr-script/"]
    n215 --> n220
    n221["YC-957-membership/"]
    n215 --> n221
    n222["YS-12474-membership/"]
    n215 --> n222
    n223["YS-12502-membership/"]
    n215 --> n223
    n224["YS-12509-membership/"]
    n215 --> n224
    n225["YS-12527-membership/"]
    n215 --> n225
    n226["YS-12528-membership/"]
    n215 --> n226
    n227["YS-12532-membership/"]
    n215 --> n227
    n228["YS-12540-membership/"]
    n215 --> n228
    n229["YS-12545-membership/"]
    n215 --> n229
    n230["YS-12545-membership-prelive/"]
    n215 --> n230
    n231["wt-Stock/"]
    n214 --> n231
    n232["DEP-322-ontc-prelive/"]
    n231 --> n232
    n233["RAIL-1529-validate-order/"]
    n231 --> n233
    n234["RAIL-1590/"]
    n231 --> n234
    n235["RAIL-1591/"]
    n231 --> n235
    n236["RAIL-1593/"]
    n231 --> n236
    n237["RAIL-1627/"]
    n231 --> n237
    n238["RAIL-1627-put/"]
    n231 --> n238
    n239["YSTEMP-9720/"]
    n231 --> n239
    n240["wt-Ticketing/"]
    n214 --> n240
    n241[".vscode/"]
    n240 --> n241
    n242["RAIL-1617/"]
    n240 --> n242
    n243["RAIL-1617-1620/"]
    n240 --> n243
    n244["RAIL-1620/"]
    n240 --> n244
    n245["ys-10146/"]
    n240 --> n245
    n246["ys-11253/"]
    n240 --> n246
    rootfiles[".claude.code-workspace<br/>.cursorrules<br/>AGENTS.md<br/>AI_DOCUMENTATION_PLAYBOOK.md<br/>CLAUDE.md<br/>Directory.Build.props<br/>Directory.Build.targets<br/>dotnet-tools.json<br/>HANDOFF-worktree.md<br/>package-lock.json<br/>package.json<br/>ticketing-membership.code-workspace"]
    root --> rootfiles
```

## Xem dạng văn bản

```powershell
tree C:\Users\user\source\repos\Claude /F /A
```

Lệnh trên in toàn bộ (rất lớn vì có `worktree`, `node_modules`); nên chỉ trỏ vào thư mục con cần xem. Xem thêm: [tree-command.md](tree-command.md).
