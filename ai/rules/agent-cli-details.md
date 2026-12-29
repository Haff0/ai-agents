# Chi tiết gọi từng CLI và tiết kiệm token

> Đọc khi [`agent-usage.md`](agent-usage.md) dẫn tới. Quyền gọi và cách giao nằm ở file đó.

## Gateway (`ai/tools/agent-gateway`)

Gateway là một dịch vụ chạy nền (tác vụ `AgentGateway`, `127.0.0.1:8765`, cần token) để gửi nhiều việc **chỉ có chữ vào, chữ ra** tới nhiều AI cùng lúc: các tài khoản codex, `agy`, `claude-cli` và vài nhà cung cấp miễn phí. Nó không sửa file (codex chạy `--sandbox read-only`) nên không thay `Invoke-AiWorker.ps1`. Gọi bằng `Invoke-Gateway.ps1 -Path /run` hoặc `/fanout`; không chạy `agent-gateway.ps1 run|fanout` khi server đang chạy (hai bản trạng thái). Chi tiết: `ai/tools/agent-gateway/README.md`.

1. **Quyền gọi như mọi lời gọi chéo:** chỉ khi người dùng yêu cầu rõ hoặc đã cho phép thường trực (mục "Quyền gọi" của `agent-usage.md`). Chỉ phiên chính (orchestrator) gọi gateway; worker, agent con và AI được gọi không gọi gateway.
2. **Mức dữ liệu theo thật, không hạ để lọt:** code, ticket và nội dung repo là `Internal`, chỉ tới `codex*`, `agy`, `claude-cli`. Tầng miễn phí (Mistral, Groq, OpenRouter, NVIDIA, Pollinations) chỉ nhận `Public`: câu hỏi chung, tài liệu công khai. Prompt có bí mật bị gateway chặn hẳn (khác `ask-ai.ps1` chỉ che bằng `[REDACTED]`).
3. **Brief tự đủ:** codex trong gateway không đọc được file repo. Nhúng đoạn code hoặc diff cần xem vào prompt (tối đa `MaxPromptChars` = 20000), nêu tiêu chí chấm như mục "Cách giao" của `agent-usage.md`.
4. **Ghi log task** mỗi lần gọi: combo, `connection` đã phục vụ, kết quả có dùng được không (không có `AI_CALLER` trong nhật ký gateway).
5. **Độ sâu và nhật ký :** `Invoke-Gateway.ps1` gửi `AI_CALLER` và `AI_CALL_DEPTH`; máy chủ từ chối `/run` và `/fanout` khi độ sâu từ 1 trở lên, và mỗi lần thử một nhà cung cấp ghi một bản `cross-ai-call` vào nhật ký chung với `ask-ai.ps1`, và `Invoke-AiWorker.ps1` cũng ghi một bản mỗi worker. Xem số lượt gọi, lỗi hạn mức và lần thành công cuối của từng tài khoản theo từng đường: `pwsh ai/tools/Get-AiUsageReport.ps1 [-Days 7]`. Đây là rào chống vòng lặp, không phải xác thực: một bên tự gọi HTTP không qua script thì không bị chặn, nên quy tắc 1 vẫn là quy tắc chính. Cần khởi động lại tác vụ `AgentGateway` sau khi cập nhật bản build.
6. Tài khoản codex khai báo ở `registry.local.json`; `gateway.json` (`CliAliases`, `Model`) phải khớp. Lệch tên model giữa hai nơi thì sửa, không để mỗi nơi một kiểu.

## Trạng thái hiện tại

CLI nào đã chạy thật, bằng chứng và giới hạn đã biết của từng CLI (registry, `ask-ai.ps1`, agy, cursor, tài khoản phụ): [`ai/notes/agent-usage-status.md`](../notes/agent-usage-status.md). Đọc khi lời gọi lỗi hoặc cần chọn target.

## Giao việc tiết kiệm token

Mỗi lượt giao việc phải trả chi phí khởi động; giảm bằng brief tốt, không bằng cách bỏ kiểm chứng.

1. **Brief nêu sẵn chỗ cần đọc hoặc sửa bằng `path:line`**, đầu vào, tiêu chí xong; không để subagent tự khám phá 30 đến 50 lần gọi công cụ để tìm mã.
2. **Nói trước dạng kết quả ngắn**: ví dụ "tối đa 15 dòng, mỗi ý có `file:dòng`". Không yêu cầu agent dán nguyên file hoặc diff. Giới hạn dòng không được làm mất ý: brief ghi rõ phải nêu đủ thay đổi đã làm, việc hỏng, điều giả định và phần chưa đọc hay chưa kiểm.
3. **Effort:** worker có tier tự lấy `effortByTier` của `ai/agents/registry.json`. Tự truyền `-Effort` thì bắt đầu từ `medium`; `high` chỉ khi brief nêu lý do (thiết kế, an toàn, lỗi khó tái hiện). Lỗi `model-declined` nghĩa là bộ lọc an toàn của model chặn: không gửi lại cùng brief cho model đó, báo người dùng.
4. **Trước khi mở worktree cô lập** (cắt từ `origin/main`), chạy `pwsh -NoProfile -File ai/tools/Test-IsolationReady.ps1 -Commit <sha> [-Repo <dir>]`. Exit 1 thì commit chưa nằm trên `origin/main`: push nó trước (hoặc xin phép người dùng), không mở worktree, tránh lượt bỏ phí.
5. **Tóm tắt, không dán lại**: ghi vào log task phần tóm tắt kết quả của agent (kết luận, `file:dòng`), không dán nguyên output hay diff.
6. **Đẩy việc sửa code nhỏ sang AI rẻ hoặc miễn phí, Claude giữ điều phối và kiểm tra:**
   - `vibe` (model miễn phí, `--max-price 0`) là worker sửa code thật: `Invoke-AiWorker.ps1 -Target vibe [-Tier T1..T4]` trong task worktree; usage ghi vào audit. Worker chạy `--approval-policy auto-approve` (người dùng chọn; chế độ headless không ai bấm duyệt được nên `accept-edits` từ chối hầu hết lệnh shell): lệnh shell của vibe tự chạy không cần duyệt, giới hạn còn lại là `--max-price 0`, trần token, time limit và quy tắc trong prompt (chỉ trong worktree, git qua gateway, không push). Luôn kiểm diff sau khi worker xong.
   - `copilot` và `cursor` cũng là worker sửa code (`Invoke-AiWorker.ps1 -Target copilot|cursor [-Model <id>]`), chỉ làm trong worktree. Copilot được ghi file, chạy `workerAllowedTools` và git qua `ai-git` (`ai/tools/git/bin`, bọc gateway; quy tắc shell của Copilot chỉ khớp theo tên lệnh), `git` gọi thẳng bị chặn. Cursor chạy `--force` (không có thì mọi lệnh shell bị từ chối, `.cursor/cli.json` không có tác dụng); chốt chặn là `.cursor/hooks.json` (git-guard, build-guard) script ghi vào worktree lúc chạy rồi xóa, worktree có sẵn `hooks.json` thiếu git-guard thì từ chối. Gateway từ chối push khi `AI_CALL_DEPTH>=1`, nên không worker nào push được; worker không build qua `fast-build`, AI chính kiểm diff và build. Copilot nạp cả hook của `.github/hooks/` và `.claude/settings.json` trong worktree: hook lỗi thì mọi tool bị chặn và worker trả lời "denied" dù exit 0, nên đọc câu trả lời và `diffStat` (file mới chưa track không hiện trong `diffStat`).
   - `opencode` là worker sửa code (`Invoke-AiWorker.ps1 -Target opencode [-Model <provider/model>]`), chạy `run --standalone --auto`. Chốt chặn là khối `permission` truyền qua `OPENCODE_CONFIG_CONTENT` (deny thắng `--auto`): `git` gọi thẳng và `dotnet build/test/msbuild/publish/run` bị chặn, gateway được phép, ghi file ngoài worktree bị chặn. Phải có `--standalone`: không có thì `run` dùng dịch vụ nền chung, không thấy biến môi trường nên bỏ qua chốt chặn.
   - AI chỉ-chữ (combo gateway như `codex-pool`, `review`, hoặc target của `ask-ai.ps1`) sửa code bằng script vá: `pwsh -NoProfile -File ai/tools/Invoke-ScriptPatch.ps1 -Combo <combo> -Worktree <task worktree> -TaskFile <task.md> -Files <a,b>`. AI trả một script chỉ gọi `Edit-PatchFile`/`Set-PatchFile`/`New-PatchFile`/`Remove-PatchFile`; script được lưu thành `.ps1`, kiểm bằng AST (chỉ hằng chuỗi, đường dẫn trong worktree) rồi mới chạy; lỗi khớp chuỗi được gửi lại AI tối đa 2 lần. Đọc `diffStat` và diff trước khi nhận.
   - Trên Windows, gateway gọi codex qua `codex.cmd`; vibe được nhận dữ liệu `Internal` chỉ khi `gateway.json` cục bộ cho phép (người dùng đã cho phép trên máy này).
7. **Đo bằng số:** `pwsh -NoProfile -File ai/tools/Get-TokenReport.ps1 [-Session <id>]` cho phiên Claude và subagent; `ai/tools/Get-AiUsageReport.ps1` cho ask-ai, worker và gateway.
8. **Đọc nhiều log hoặc tài liệu dài (trên ~100 KB): cắt trước, chia lô, chạy lần lượt.** Ngân sách lượt (`budget-guard-hook.ps1`, mặc định ở `budget` của `ai/project.json`; chỉ cảnh báo) tính chung cho AI chính và mọi subagent; tiếng Việt có dấu tốn token hơn tiếng Anh, và mỗi subagent trả lại chi phí khởi động.
   - Cắt bằng script, không bằng LLM: `pwsh -NoProfile -File ai/tools/Get-LogDigest.ps1 -Path <thư mục hoặc file, phân cách dấu phẩy> -OutDir <thư mục tạm ngoài repo> [-Since <ngày>] [-BatchKB 60] [-Fields "Found,Kết luận,..."]`. Script giữ tiêu đề, "Trạng thái hiện tại", heading entry và các trường Found/Fact/Kết luận/Root cause/Open, bỏ code fence, rồi chia thành `batch-NN.md` tối đa `-BatchKB` KB. Agent đọc batch, chỉ mở log gốc (dòng `<!-- source: ... -->`) khi batch thiếu chi tiết, và đọc theo offset hoặc Grep, không đọc cả file.
   - Mỗi batch một subagent, **chạy lần lượt, không song song**: kết quả batch trước giúp batch sau khỏi đọc lại. Sau mỗi batch ghi kết quả ra một file trung gian để lượt sau tiếp tục, không đọc lại.
   - Ước lượng trước: ~1 KB tiếng Việt ≈ 300–400 token, cộng ~20–30k token khởi động cho mỗi subagent. Tổng ước lượng vượt ~60% ngân sách lượt thì chia sang nhiều lượt, hoặc để routine hằng đêm xử lý phần log mới.
   - Agent đọc log chỉ trả nhận định kèm `path:line`, không tự mở code để xác minh; AI chính chỉ xác minh những mục sẽ dùng (ghi inbox, sửa rule), bằng Grep hoặc đọc theo offset.
9. **Plan dài: mỗi phase (hoặc nhóm phase nhỏ) chạy trong một phiên mới.** Phiên điều phối chỉ giữ plan và một file tiến độ ngắn (phase xong, phase đang chạy, quyết định, việc tồn); phiên mới của phase đọc plan, file tiến độ và đúng phần cần thiết, không đọc lại lịch sử phiên trước. Lý do: output lớn trong lịch sử bị đọc lại ở mọi lượt sau.

## Giới hạn kiểm soát

Chỉ Claude có hook nhật ký shell (xem `ai/README.md`). Codex, agy, Copilot và Cursor không có, nên nhật ký gọi chéo do `ask-ai.ps1` tự ghi (Phase 2). Quy tắc này không thay đổi điều đó.
