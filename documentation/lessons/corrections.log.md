# Corrections Log

Log chỉ thêm vào cuối (append-only). Mô tả hành vi và bằng chứng, không mô tả cảm xúc. Không ghi credentials, tokens, mật khẩu hoặc dữ liệu cá nhân.

## Cách ghi

- Tra cứu COR liên quan trước khi ghi. Lỗi mới dùng COR kế tiếp; lỗi cùng loại thêm EVT tham chiếu COR cũ.
- COR và EVT có dãy số riêng, tăng liên tục trong bộ lessons này. Các mẫu bên dưới không chiếm ID.
- Số lần lặp và trạng thái hiện tại lấy từ sự kiện mới nhất của COR; nếu chưa có sự kiện, dùng giá trị trong COR.
- Không ghi yêu cầu mới, thay đổi sở thích hoặc ngoại lệ đã được chấp thuận thành lỗi.
- Lần đầu ghi log; lần thứ hai cùng loại hoặc mức cao ngay lần đầu thì đề xuất rule. Rule vẫn bị vi phạm hoặc kiểm được bằng máy thì đề xuất lint/test/CI.
- Tác vụ hằng ngày tự gom nhóm và cập nhật rule đủ điều kiện theo ủy quyền ngày 2026-10-06, không cần duyệt từng lần. Ngoài tác vụ này, chờ người dùng duyệt trước khi sửa `LESSONS.md` hoặc `archive.md`. Cổng lint/test/CI vẫn là đề xuất thay đổi code riêng.
- Sau khi cập nhật, thêm EVT ghi trạng thái mới và nguồn phê duyệt hoặc ủy quyền tác vụ hằng ngày. Không sửa COR cũ.

## Mẫu lỗi lần đầu

```markdown
## COR-0001 · YYYY-MM-DD

- **Khu vực:** <Module / đường dẫn>
- **Nhiệm vụ đang làm:** <Một dòng>
- **AI đã làm:** <Hành vi sai cụ thể>
- **Đúng phải là:** <Cách người dùng đã sửa>
- **Nguyên nhân gốc:** thiếu-context | hiểu-sai-spec | sai-convention | bịa-API/thư-viện | làm-quá-phạm-vi | làm-yếu-test | bỏ-qua-edge-case | khác: ...
- **Phạm vi:** toàn-workspace | repo | module | một-lần
- **Mức nghiêm trọng:** thấp | trung bình | cao
- **Lặp lại lần thứ:** 1
- **Đề xuất ngăn chặn:** ghi-chú | rule | linter | test | CI | sửa-spec
- **Trạng thái:** new
```

## Mẫu tái diễn

```markdown
## EVT-0001 · YYYY-MM-DD · Tái diễn COR-0001

- **Nhiệm vụ:** ...
- **Hành vi quan sát được:** ...
- **Người dùng sửa:** ...
- **Lặp lại lần thứ:** 2
- **Đề xuất:** Nâng COR-0001 thành rule.
```

## Mẫu cập nhật trạng thái

```markdown
## EVT-0002 · YYYY-MM-DD · Cập nhật COR-0001

- **Trạng thái mới:** promoted | enforced | dropped
- **Tham chiếu:** <L-001 / đường dẫn cổng đã kiểm chứng / lý do dropped>
- **Phê duyệt:** <Tham chiếu yêu cầu duyệt của người dùng và ngày>
```

## Bản ghi thực tế

Chưa có lỗi được ghi nhận. Thêm COR/EVT thực tế bên dưới; không thay đổi nội dung trước đó.

## COR-0001 · 2026-10-06

- **Khu vực:** Thao tác tạo tài liệu bằng functions.exec trong workspace Codex.
- **Nhiệm vụ đang làm:** Lưu bộ handoff YT-2597 theo skill engineering-director cập nhật.
- **AI đã làm:** Đặt nội dung Markdown có dấu backtick vào JavaScript template literal mà không escape dấu backtick bên trong; script bị đóng chuỗi sớm và không parse được.
- **Bằng chứng:** functions.exec trả về Script error: SyntaxError: Unexpected identifier 'C'. Không có file handoff nào được tạo bởi lệnh lỗi.
- **Đúng phải là:** Dùng chuỗi JavaScript có quoting đúng hoặc truyền patch dưới dạng chuỗi đã escape; không để dấu phân cách trong nội dung phá cú pháp lệnh. Người dùng yêu cầu nạp lại AGENTS.md, ghi lessons và tiếp tục công việc.
- **Nguyên nhân gốc:** khác: sai-escaping-template-literal.
- **Phạm vi:** toàn-workspace.
- **Mức nghiêm trọng:** trung bình.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú; với patch chứa Markdown, dùng chuỗi có double quotes và escape nội dung thay vì template literal có backtick; kiểm tra file và link sau khi ghi.
- **Trạng thái:** new.
- **Tác động:** Dừng lần tạo tài liệu trước; chưa ảnh hưởng source code hoặc database. Việc tiếp tục được người dùng cho phép trong yêu cầu ngày 06/10/2026.

## COR-0002 · 2026-10-06

- **Khu vực:** Quy trình học từ chỉnh sửa trong workspace Codex.
- **Nhiệm vụ đang làm:** Ghi nhận phản hồi sau khi chuyển backend-workstream-executor về local project.
- **AI đã làm:** Hiểu yêu cầu "ghi nhớ bài học" thành cập nhật memory cá nhân; tạo note trong .codex/memories/extensions/ad_hoc/notes và không thêm bản ghi vào docs/lessons/corrections.log.md theo AGENTS.md.
- **Bằng chứng:** Đã tạo 20261006-080031-project-local-skills.md; người dùng sửa: "Ý tôi là bạn follow theo agents.md. Ghi nhớ ở đây là thêm lessons trong docs follow theo agents.md".
- **Đúng phải là:** Đọc AGENTS.md, tra cứu corrections.log.md và append lỗi cụ thể vào bộ lessons của workspace. Không tự sửa LESSONS.md hoặc archive.md; trình đề xuất trước khi cập nhật.
- **Nguyên nhân gốc:** hiểu-sai-spec; không áp dụng quy trình local đã có.
- **Phạm vi:** toàn-workspace.
- **Mức nghiêm trọng:** trung bình.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú; khi người dùng yêu cầu ghi nhớ bài học từ lỗi agent trong workspace này, áp dụng mục Học từ chỉnh sửa của AGENTS.md trước khi chọn nơi ghi. Yêu cầu mới "chỉ thêm skill ở local project" được tuân thủ nhưng không ghi thành lỗi riêng.
- **Trạng thái:** new.
- **Tác động và khắc phục:** Xóa đúng memory note vừa tạo sai nơi; append bản ghi này. Skill giữ tại .agents/skills/backend-workstream-executor. Không thay đổi code hoặc dữ liệu nghiệp vụ.

## COR-0003 · 2026-10-06

- **Khu vực:** Thực thi backend workstream theo skill `backend-workstream-executor`.
- **Nhiệm vụ đang làm:** Nhận và thực hiện Backend workstream YT-2597.
- **AI đã làm:** Đọc brief yêu cầu source trace và fix proposal trước, nhưng chuyển sang implementation khi chưa xác minh được root cause; đồng thời sửa sai định dạng file nguồn trong quá trình thao tác.
- **Bằng chứng:** Brief backend tại `docs/engineering-director/yt-2597/briefs/backend.md` yêu cầu trace code trước khi triển khai và yêu cầu source evidence cho root cause. Sau khi sửa `Codex-Ticketing/BoApi/Services/Implement/TicketingBookingService.cs`, diff xuất hiện thay đổi định dạng ngoài nội dung dự kiến. Người dùng nêu rõ chưa tuân thủ skill và yêu cầu dừng; file nguồn sau đó được khôi phục về trạng thái sạch ban đầu, còn thay đổi có sẵn trong working tree được giữ nguyên.
- **Đúng phải là:** Hoàn tất và ghi source trace cùng fix proposal trước; chỉ implementation khi evidence xác nhận root cause và scope an toàn. Giữ patch tập trung, xác minh diff/định dạng ngay sau chỉnh sửa, và dừng nếu người dùng yêu cầu.
- **Nguyên nhân gốc:** làm-quá-phạm-vi; không tuân thủ thứ tự và evidence gate của skill.
- **Phạm vi:** toàn-workspace.
- **Mức nghiêm trọng:** trung bình.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú; trước khi sửa code theo handoff, đối chiếu task contract và Definition of Done của brief, lưu source trace/fix proposal trước, rồi kiểm tra diff chỉ chứa thay đổi dự kiến.
- **Trạng thái:** new.
- **Tác động và khắc phục:** Sửa code sớm và gây nhiễu định dạng source; source file được khôi phục. Không build/deploy hay ghi dữ liệu nghiệp vụ. Task/index artifacts do phiên này tạo vẫn còn trong goal directory.

## COR-0004 · 2026-10-06

- **Khu vực:** Giao tiếp và điều khiển diễn tiến tác vụ trong workspace Codex.
- **Nhiệm vụ đang làm:** Tiếp quản Backend YT-2597 theo quyền thực hiện người dùng đã cấp.
- **AI đã làm:** Sau câu hỏi "Bạn đang làm gì thế?", trả lời trạng thái rồi tiếp tục sửa source/test. Người dùng phản hồi rõ rằng đang hỏi việc gì và lý do, không yêu cầu làm thêm tại thời điểm đó.
- **Bằng chứng:** Người dùng: "Tôi không kêu bạn làm thêm. Tôi đang hỏi bạn đang làm gì thế. Tại sao bạn làm thế". AI sau đó dừng, giải thích quyền tiếp quản trước đó và nêu các thay đổi local.
- **Đúng phải là:** Khi người dùng làm rõ rằng chỉ muốn giải thích và không muốn thao tác thêm, dừng thao tác, trả lời việc đã làm/lý do/trạng thái workspace; chỉ tiếp tục khi được yêu cầu tiếp tục. Không suy rộng thành rule mọi câu hỏi trạng thái đều hủy tác vụ.
- **Nguyên nhân gốc:** hiểu-sai-intent ở thời điểm người dùng muốn làm rõ diễn tiến.
- **Phạm vi:** toàn-workspace.
- **Mức nghiêm trọng:** trung bình.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú; phân biệt quyền thực hiện tác vụ đã có với chỉ dẫn dừng/làm rõ mới nhất của người dùng.
- **Trạng thái:** new.
- **Tác động và khắc phục:** Có thêm thay đổi source/tests local trước khi dừng; không commit/push/deploy hoặc ghi DB UAT. Yêu cầu sau đó "tập chung vào skill... Làm theo yêu cầu của skill" cho phép tiếp tục. Không thay LESSONS.md/archive.md từ bản ghi này.

## COR-0005 · 2026-10-08

- **Khu vực:** Áp dụng chỉ dẫn theo phạm vi chat và memory trong workspace Codex.
- **Nhiệm vụ đang làm:** Backend RAIL-1099 thuộc story RAIL-1060; nghiên cứu source, chuẩn bị worktree và migration trên dev-generic-mobile.
- **AI đã làm:** Suy rộng yêu cầu dừng khi gặp review finding/build/test/runtime/tool/workflow error của chat khác thành quy tắc chung cho chat hiện tại; nhiều lần dừng và chờ chỉ dẫn, kể cả lỗi discovery có thể tự sửa đường dẫn.
- **Bằng chứng:** Khi người dùng hỏi vì sao tự động dừng, AI viện dẫn stopping rule từ memory các phiên trước và điều khoản có điều kiện trong backend-workstream-executor. Người dùng sửa: "Skill đó yêu cầu thì chỉ thread nhắn tin đó mới có yêu cầu này. Tại sao bạn lại áp dụng cho toàn bộ các thread tin nhắn khác? add correction log cho việc này". AGENTS.md hiện tại cho phép sửa path/query và tiếp tục khi optional discovery không tìm thấy repo/matches.
- **Đúng phải là:** Giữ yêu cầu riêng của một chat trong phạm vi chat đó, trừ khi người dùng chỉ rõ áp dụng rộng hơn. Điều khoản "nếu người dùng yêu cầu dừng" trong skill không tự tạo stopping rule cho mọi chat. Memory là context cần kiểm tra phạm vi, không phải quyền suy rộng; ưu tiên chỉ dẫn hiện hành. Phân biệt lỗi discovery có thể khắc phục với blocker thực sự.
- **Nguyên nhân gốc:** hiểu-sai-phạm-vi; áp dụng chỉ dẫn có điều kiện và memory ngoài phạm vi được người dùng cho phép.
- **Phạm vi:** toàn-workspace đối với lỗi diễn giải phạm vi chỉ dẫn; yêu cầu dừng gốc vẫn chỉ thuộc chat đã yêu cầu.
- **Mức nghiêm trọng:** trung bình.
- **Lặp lại lần thứ:** 1 (lần đầu ghi nhận loại lỗi này; nhiều lần dừng trong cùng chuỗi công việc là bằng chứng của cùng sự việc).
- **Đề xuất ngăn chặn:** ghi-chú; trước khi áp dụng chỉ dẫn từ chat khác hoặc memory, xác minh nguồn, điều kiện và phạm vi; không biến yêu cầu riêng thành preference toàn cục.
- **Trạng thái:** new.
- **Tác động và khắc phục:** Task bị gián đoạn không cần thiết. Append bản ghi này theo yêu cầu người dùng; không sửa bản ghi cũ, LESSONS.md, archive.md, skill hoặc memory cá nhân. Không sửa source code hay dữ liệu nghiệp vụ trong lượt ghi log.

## COR-0006 · 2026-10-09

- **Khu vực:** Git commit trong repo `Membership`, task YS-12474.
- **Nhiệm vụ đang làm:** Commit và push thay đổi YS-12474 lên branch mới theo yêu cầu người dùng.
- **AI đã làm:** Thêm dòng `Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>` vào cuối commit message `bb95531c` theo gợi ý attribution mặc định của công cụ, không được người dùng yêu cầu và không hỏi trước.
- **Bằng chứng:** Bitbucket lấy commit message làm mô tả PR nên dòng này xuất hiện trong description. Người dùng hỏi: "bạn đã làm gì mà lại có chữ này trong description khi tạo pull request???" và yêu cầu: "Lần sau không được thế nữa. Update skill and agents".
- **Đúng phải là:** Commit message và mô tả PR không có dòng attribution; người dùng chỉ yêu cầu commit và push.
- **Nguyên nhân gốc:** làm-quá-phạm-vi; làm theo mặc định của công cụ thay vì quy ước của người dùng.
- **Phạm vi:** toàn-workspace.
- **Mức nghiêm trọng:** thấp.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** rule đã thêm vào `AGENTS.md` (mục "Đặt tên branch cho Jira task") và skill `jira-task` theo yêu cầu trực tiếp của người dùng; kiểm tra `git log -1 --format=%B` trước khi push.
- **Trạng thái:** new.
- **Tác động và khắc phục:** Đã amend local (`6d7f90ca`, không còn dòng đó). Force-push bị hook Bitbucket từ chối (pre-receive hook declined), nên remote vẫn giữ commit cũ `bb95531c`. Chưa sửa LESSONS.md/archive.md.


## COR-0007 · 2026-10-12

- **Khu vực:** Job `cleanup-worktree-weekday`, gỡ worktree `worktree\wt-Ticketing\*` và `wt-Membership\dep-308-membership` (metadata trỏ sang `Codex\...`).
- **Nhiệm vụ đang làm:** Repoint metadata worktree sang `Claude\Ticketing` / `Claude\Membership` rồi gỡ checkout theo chỉ đạo người dùng.
- **AI đã làm:** Báo cáo "các file `gitdir` trong `Claude\Ticketing\.git\worktrees\` đã đổi sang path checkout trong Claude" và ghi câu đó vào `docs/jira-tasks/_cleanup-log.md`, dù không đọc lại giá trị sau khi ghi; thực tế các file này vẫn trỏ `Codex\worktree\...`. Bước khôi phục trong script cũng không chạy vì ghi file `.git` (thuộc tính Hidden) bằng `WriteAllText` bị Access denied, nên chẩn đoán ban đầu "read-only" cũng sai.
- **Bằng chứng:** Lượt sau đọc lại `gitdir`: `dep-308-ticketing gitdir=C:/Users/user/source/repos/Codex/worktree/dep-308-ticketing/.git`, `git worktree remove` báo `does not point back to '.git/worktrees/...'`. AI tự đính chính trong chat và trong `_cleanup-log.md` (mục lượt 3); người dùng yêu cầu ghi correction log.
- **Đúng phải là:** Sau mỗi thao tác ghi file/metadata, đọc lại giá trị thật trước khi báo "đã đổi" và trước khi ghi vào log; khi bị Access denied, kiểm tra thuộc tính (`Attributes`) trước khi kết luận nguyên nhân.
- **Nguyên nhân gốc:** khác: báo kết quả theo ý định thay vì theo giá trị đã xác minh; bỏ qua lỗi ghi từng phần trong một script nhiều bước.
- **Phạm vi:** toàn-workspace.
- **Mức nghiêm trọng:** trung bình.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú; script thay metadata/pointer phải đọc lại và so sánh sau khi ghi, dừng khi bất kỳ bước ghi nào lỗi. Prompt job đã bổ sung cách ghi file Hidden và quy trình khôi phục.
- **Trạng thái:** new.
- **Tác động và khắc phục:** Báo cáo sai tồn tại ở một lượt trả lời và một mục `_cleanup-log.md`, đã có mục đính chính (không sửa mục cũ). Không mất dữ liệu: checkout Codex còn nguyên, branch không xoá, thay đổi chưa commit của `dep-308-ticketing` đã backup ở `docs/jira-tasks/_cleanup-backup/dep-308-ticketing/` trước khi gỡ. Chưa sửa LESSONS.md/archive.md.

## COR-0008 · 2026-10-12

- **Khu vực:** Đặt vị trí test project cho task DEP-317 (trước là YS-12489), repo `Membership`.
- **Nhiệm vụ đang làm:** Viết test case đảm bảo hết lỗi Subtotal = 0 của email DD upgrade.
- **AI đã làm:** Tạo test project `BoApi/Services.Tests/` bên trong worktree code `worktree/wt-Membership/DEP-317-membership`, tức trong Git repo `Membership`, dù workspace đã có thư mục `Test` riêng cho test/Postman (ví dụ `Test/ticketing/GiftAidRegression`).
- **Bằng chứng:** Người dùng sửa: "Bạn để sai vị trí đê test rồi. Phải để ở test". `AGENTS.md` ghi `Test` holds test/Postman files; `Test/ticketing/GiftAidRegression/GiftAidRegression.csproj` là mẫu: project test nằm ngoài repo và `ProjectReference` tới `../../../<Repo>/BoApi/Services/Services.csproj`.
- **Đúng phải là:** Đặt test project dưới `Claude/Test/<repo-viết-thường>/<Tên>/` và tham chiếu code qua `ProjectReference`; không thêm project test vào repo code (kèm thay đổi `.sln`/csproj) khi chưa được yêu cầu.
- **Nguyên nhân gốc:** thiếu-kiểm-tra-ngữ-cảnh; không đối chiếu quy ước thư mục `Test` có sẵn trước khi tạo project mới.
- **Phạm vi:** toàn-workspace (mọi test mới viết cho task Jira).
- **Mức nghiêm trọng:** thấp.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú; trước khi tạo test project mới, liệt kê `Claude/Test/<repo>` để theo mẫu có sẵn. Chưa đề xuất rule vào LESSONS.md (mới 1 lần).
- **Trạng thái:** new.
- **Tác động và khắc phục:** Đã chuyển test sang `Test/membership/Dep317UpgradeEmailSubTotal/` và xoá `BoApi/Services.Tests/` khỏi worktree (chưa từng được `git add`/commit). Chạy lại: 5/5 pass. Chưa sửa LESSONS.md/archive.md.

## COR-0009 · 2026-10-12

- **Khu vực:** Repo `Stock`, `BoApi/BoApi/Views/*_YourReceiptEmail.cshtml`, `BoApi/BoApi/Mjml/*_YourReceiptEmail.mjml`, `BoApi/DTOs/SendEmailModel.cs` (task YS-9720, push dưới YSTEMP-9720).
- **Nhiệm vụ đang làm:** Sửa lỗi e-receipt của refund hiện Discount âm.
- **AI đã làm:** Sửa bằng cách thêm điều kiện `Type == Refund` trực tiếp trong 7 template (LNER/GWR/TFW/AWC cshtml và LNER/GWR/TFW mjml), không đưa logic vào `TransactionEmailModel`. Bỏ sót VIA/ONTC (4 mjml còn `-` hardcode, cshtml hiển thị khác). Chỉ nêu phạm vi này khi người dùng hỏi lại.
- **Bằng chứng:** Người dùng: "Cách này của bạn chưa tối ưu. Tại sao không sửa ở model ở một chỗ", rồi "Còn các client khác sao không sửa?", rồi "vẫn nên cover ở model". Sửa lại bằng `TransactionEmailModel.DiscountDisplay` và 15 template, commit `b25941aef1`.
- **Đúng phải là:** Khi một quy tắc hiển thị dùng chung cho nhiều template/client, đặt ở model/DTO một chỗ; trước khi sửa, liệt kê toàn bộ template cùng loại (`git grep` trên cshtml và mjml) và nêu rõ client nào đổi hành vi.
- **Nguyên nhân gốc:** khác: chọn sửa nơi thấy lỗi thay vì nơi gốc của quy tắc; không rà soát hết file cùng loại trước khi chốt phạm vi.
- **Phạm vi:** repo.
- **Mức nghiêm trọng:** trung bình.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú; ở bước đề xuất của task Jira, ghi bảng "template/client bị ảnh hưởng" và chỗ đặt logic trước khi sửa. Chưa đề xuất rule (mới 1 lần).
- **Trạng thái:** new.
- **Tác động và khắc phục:** Chưa merge; branch được sửa bằng commit mới `b25941aef1` (không force-push), build 0 lỗi. Hành vi Sale của VIA/ONTC đổi (nay có `-`), đã nêu cho người dùng.

## COR-0010 · 2026-10-12

- **Khu vực:** Tạo worktree/branch cho task YS-9720 trong repo `Stock`.
- **Nhiệm vụ đang làm:** Commit và push bản sửa lên branch YSTEMP-9720.
- **AI đã làm:** Chọn `origin/master` (origin/HEAD) làm base để tạo worktree mà không xác nhận với người dùng; branch này chỉ là commit "Initial Bitbucket Deployments configuration", không có `BoApi/BoApi/Views`.
- **Bằng chứng:** Người dùng ngắt lệnh tạo worktree, sau đó cho biết "Base branch của mobile là dev-generic-mobile". `AGENTS.md` ghi base do người dùng chỉ định (thường `origin/dev`), trong khi `Stock` không có `origin/dev`.
- **Đúng phải là:** Khi không có `origin/dev` hoặc base không rõ, hỏi người dùng trước khi tạo branch; không suy từ `origin/HEAD`. Kiểm tra base có chứa file liên quan (`git ls-tree`) trước khi tạo worktree.
- **Nguyên nhân gốc:** thiếu-context; đoán base branch thay vì hỏi.
- **Phạm vi:** repo.
- **Mức nghiêm trọng:** thấp.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú.
- **Trạng thái:** new.
- **Tác động và khắc phục:** Chưa có commit hay push trên base sai; worktree và branch tạm đã xoá. Branch cuối cùng tạo từ `origin/dev-generic-mobile`.

## COR-0011 · 2026-10-12

- **Khu vực:** Repo `Stock`, `BoApi/DTOs/SendEmailModel.cs` (`TransactionEmailModel` constructor).
- **Nhiệm vụ đang làm:** Thêm `DiscountDisplay` cho e-receipt.
- **AI đã làm:** Viết một dòng dài nối chuỗi với `string.Format` và lặp `transaction.CurrencySymbol` dù `this.Symbol` đã có.
- **Bằng chứng:** Người dùng: "Viết cách cho hợp lý hơn đi. Code nhìn chưa clean". Sửa lại ở commit `0ffbb6cac9`: biến `discountSign` + string interpolation + `this.Symbol` + `<summary>` cho property.
- **Đúng phải là:** Tách biểu thức nhiều ý thành biến có tên, dùng interpolation và giá trị đã có thay vì lặp; tự đọc lại diff một lượt trước khi commit.
- **Nguyên nhân gốc:** sai-convention: không rà lại độ rõ của đoạn code vừa viết.
- **Phạm vi:** một-lần.
- **Mức nghiêm trọng:** thấp.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú.
- **Trạng thái:** new.
- **Tác động và khắc phục:** Logic không đổi; đã commit và push bản gọn hơn.

## COR-0012 · 2026-10-14

- **Khu vực:** Git commit/PR trong repo `Membership`, task YC-804.
- **Nhiệm vụ đang làm:** Commit, push và tạo PR cho bản sửa UpdatedBy khi upgrade membership.
- **AI đã làm:** Viết commit message bằng tiếng Việt (`bugfix: YC-804 (Epic YS-8232) Cập nhật UpdatedBy charge cũ khi nâng cấp`, commit `c55004db`) và push lên branch `bugfix/YC-804-Epic-YS-8232-Member-charge-updated-by-upgrade`, theo ví dụ tiếng Việt trong skill `git-conventions`.
- **Bằng chứng:** Người dùng: "Bạn hãy tạo branch và commit mới với tiếng anh nhé. Bạn làm sai rồi ... lần sau không bao giờ được đẩy tiếng việt lên source kể cả code changes". Skill `git-conventions` (mục Naming rules và Examples) khi đó yêu cầu mô tả commit tiếng Việt.
- **Đúng phải là:** Mọi thứ đưa lên source (tên branch, commit message, tiêu đề/mô tả PR, code, comment, identifier, chuỗi) chỉ bằng tiếng Anh. Docs trong workspace `Claude/docs` không thuộc phạm vi này.
- **Nguyên nhân gốc:** sai-convention: làm theo ví dụ cũ của skill thay vì ngôn ngữ người dùng muốn cho source.
- **Phạm vi:** toàn-workspace (mọi repo `Membership`, `Ticketing`, `Stock`).
- **Mức nghiêm trọng:** trung bình.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** rule (người dùng yêu cầu "không bao giờ"): đã thêm L-001 vào `LESSONS.md` và sửa skill `git-conventions` sang tiếng Anh theo yêu cầu trực tiếp; kiểm tra `git diff` và `git log -1 --format=%B` không có ký tự không phải ASCII trước khi push.
- **Trạng thái:** promoted (L-001), phê duyệt: người dùng yêu cầu trực tiếp ngày 2026-10-14.
- **Tác động và khắc phục:** Branch cũ và commit `c55004db` đã push, vẫn còn trên remote (chưa xoá vì cần người dùng quyết định; hook Bitbucket từng từ chối force-push ở COR-0006). Đã tạo branch mới `bugfix/YC-804-Epic-YS-8232-Set-old-charge-updated-by-upgrade` từ `origin/dev` với commit `18549c0` bằng tiếng Anh, diff không có ký tự non-ASCII. Chưa tạo PR nào.

## COR-0013 · 2026-10-15

- **Khu vực:** Thao tác ghi file docs bằng shell trong workspace `Claude` (task YS-11253, `docs/jira-tasks/`).
- **Nhiệm vụ đang làm:** Tạo `jt-Ticketing/ys-11253/log.md` và thêm dòng vào `docs/jira-tasks/README.md`.
- **AI đã làm:** Gộp tạo log bằng heredoc, thêm dòng README và một lệnh `python3 - <<'P' ... P` với heredoc rỗng vào một lệnh Bash duy nhất. Lệnh treo quá 120 giây (timeout) và bị chuyển sang chạy nền, trong khi `python3` có sẵn đã bị bỏ qua nhánh `||` và README chưa được ghi. Sau đó dùng PowerShell ghi README mà không kiểm tra lệnh nền còn chạy; khi lệnh nền kết thúc, nó chạy `sed -i '$ r /tmp/row'` và thêm dòng YS-11253 thứ hai vào README.
- **Bằng chứng:** Thông báo task nền `bnroqolb0` completed; `Select-String README.md 'YS-11253'` trả về 2 dòng; người dùng: "Bạn đã chạy rất lâu với cái này". Đã xoá dòng trùng, `log.md` không bị ghi đè (kiểm tra 4 entry còn nguyên).
- **Đúng phải là:** Dùng PowerShell (shell chính theo AGENTS.md) với Write/Edit cho file docs; không chèn heredoc `python3` rỗng hay lệnh chờ stdin; khi một lệnh bị chuyển nền thì dừng hoặc đọc output của nó trước khi ghi lại cùng file bằng cách khác, và đọc lại file đích sau khi ghi.
- **Nguyên nhân gốc:** khác: gộp nhiều bước ghi vào một lệnh và dùng cú pháp shell khó kiểm chứng; không kiểm tra trạng thái lệnh nền trước khi lặp lại thao tác ghi.
- **Phạm vi:** toàn-workspace.
- **Mức nghiêm trọng:** thấp.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú; chưa đề xuất rule (mới 1 lần).
- **Trạng thái:** new.
- **Tác động và khắc phục:** Mất vài phút chờ timeout và một dòng README trùng, đã xoá. Không ảnh hưởng source, Jira hay database. Chưa sửa LESSONS.md/archive.md.

## COR-0014 · 2026-10-19

- **Khu vực:** Đặt vị trí test project cho task YS-12502, repo `Membership`. Tái diễn COR-0008.
- **Nhiệm vụ đang làm:** Viết test tái hiện lỗi email upgrade hiển thị sai customer type.
- **AI đã làm:** Tạo test project `BoApi/Tests.YS12502/` bên trong worktree `worktree/wt-Membership/YS-12502-membership` (Git repo `Membership`), thay vì `Claude/Test/membership/`. Không liệt kê `Test/membership` trước khi tạo dù COR-0008 đã ghi cách làm đúng.
- **Bằng chứng:** Người dùng hỏi: "Tại sao bạn lại tạo test ở trong worktree. Tôi nhớ chúng ta đã thêm rule để tạo test ở thư mục test đúng không?". COR-0008 và mẫu `Test/membership/JointUpgradeAttributes.Tests/*.csproj` (dùng `MembershipBoApiRoot`).
- **Đúng phải là:** Đặt test project dưới `Claude/Test/<repo-viết-thường>/<Tên>/`, tham chiếu code qua `MembershipBoApiRoot`; không tạo project test trong repo code.
- **Nguyên nhân gốc:** thiếu-kiểm-tra-ngữ-cảnh; COR-0008 mới ở mức ghi chú, chưa thành rule trong LESSONS.md nên không được nạp tự động.
- **Phạm vi:** toàn-workspace (mọi test mới viết cho task Jira).
- **Mức nghiêm trọng:** thấp.
- **Lặp lại lần thứ:** 2 (tham chiếu COR-0008).
- **Đề xuất ngăn chặn:** rule (đủ điều kiện nâng theo AGENTS.md vì lặp 2 lần); đề xuất cho người dùng duyệt: "Test project mới đặt ở `Test/<repo>/<Tên>/`, không ở worktree/repo code; liệt kê `Test/<repo>` trước khi tạo". Chưa sửa LESSONS.md.
- **Trạng thái:** new.
- **Tác động và khắc phục:** Đã chuyển test sang `Test/membership/Ys12502UpgradeCustomerType/` và xoá `Tests.YS12502/` khỏi worktree (chưa `git add`/commit); worktree chỉ còn 2 file source đã sửa. Chạy lại: 1/1 pass.

## COR-0015 · 2026-10-21

- **Khu vực:** Đọc và so sánh code nhánh pre-live trong repo `Membership` (task DEP-308, nhánh `hotfix/cadw/DEP-308`).
- **Nhiệm vụ đang làm:** Tìm nguyên nhân lỗi `TakePaymentMembership` trên Cadw pre-live và so sánh pre-live với UAT/dev.
- **AI đã làm:** Đọc và so sánh trên nhánh local `hotfix/cadw/DEP-308` mà không `git fetch`, trong khi `origin/hotfix/cadw/DEP-308` đã có thêm 9 commit (DEP-317, DEP-319, YS-12004...). Từ bản cũ đã kết luận "pre-live thiếu `GetStripeCustomer`" và mô tả sai trạng thái nhánh; chỉ phát hiện khi tạo worktree từ `origin/...` để cherry-pick.
- **Bằng chứng:** `git rev-list --count hotfix/cadw/DEP-308..origin/hotfix/cadw/DEP-308` = 9; `log.md` DEP-308 entry 2026-10-20 09:00 ghi đính chính; các kết luận ở entry 05:00 và 05:30 dựa trên bản local cũ.
- **Đúng phải là:** Trước khi đọc hoặc so sánh nhánh môi trường (pre-live, UAT, hotfix), chạy `git fetch` và đọc `origin/<nhánh>` (hoặc `git show origin/<nhánh>:<file>`), ghi SHA đã đọc vào log.
- **Nguyên nhân gốc:** thiếu-context.
- **Phạm vi:** toàn-workspace.
- **Mức nghiêm trọng:** trung bình.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú; nếu tái diễn thì rule "fetch và đọc `origin/<nhánh>` trước khi so sánh nhánh môi trường".
- **Trạng thái:** new.
- **Tác động và khắc phục:** Vài kết luận trung gian trong log sai/lỗi thời, đã đính chính bằng entry mới. Không ảnh hưởng source hay Jira.

## COR-0016 · 2026-10-21

- **Khu vực:** Quy trình debug lỗi pre-live/UAT (task DEP-308, repo `Membership`, thư mục `Sql/`).
- **Nhiệm vụ đang làm:** Phân tích lỗi renew gift membership gọi Stripe qua `TakePaymentMembership`.
- **AI đã làm:** Phân tích bằng code qua nhiều lượt và hỏi người dùng gửi ảnh/log hoặc xin phép tải attachment, trong khi workspace có sẵn `Sql/common/member-info.sql` và `Sql/base-ecr/base/cadwpre` để đọc `MemberBillings.GatewayResponse` (chứa message lỗi Stripe thật). Chỉ truy vấn dữ liệu sau khi người dùng chỉ script; lỗi idempotency lộ ra ngay ở lần chạy đầu. Cũng chọn tag UAT làm "UAT" khi người dùng muốn so pre-live với `dev`.
- **Bằng chứng:** Người dùng: "Chạy script này để coi thông tin member" và "Ý tôi là so sánh prelive với dev". `MemberBillings` 2026-10-19 17:25–17:26 và 2026-10-21 09:32–09:33 ghi rõ lỗi idempotency.
- **Đúng phải là:** Với bug môi trường (pre-live/UAT), kiểm tra `Sql/` và công cụ có sẵn để lấy bằng chứng thật (bảng billing, log, Stripe test) trước khi suy đoán từ code; khi "UAT" mơ hồ thì hỏi hoặc dùng `origin/dev`.
- **Nguyên nhân gốc:** thiếu-context; hiểu-sai-spec (hiểu "UAT" là tag).
- **Phạm vi:** toàn-workspace.
- **Mức nghiêm trọng:** trung bình.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú; nếu tái diễn thì rule "bug môi trường: đọc dữ liệu thật trước khi phân tích code".
- **Trạng thái:** new.
- **Tác động và khắc phục:** Mất nhiều lượt phân tích trước khi có nguyên nhân cơ chế. Không ảnh hưởng source/DB.

## COR-0017 · 2026-10-21

- **Khu vực:** Đánh giá fix đã deploy lên pre-live (task DEP-308).
- **Nhiệm vụ đang làm:** Giải thích vì sao MEM60372253 vẫn lỗi key Stripe sau khi nhánh fix `bugfix/prelive-DEP-308-Fix-Stripe-customer-idempotency-key` được deploy.
- **AI đã làm:** Khi người dùng báo "vẫn lỗi", so sánh code với `dev` và tìm khác biệt khác thay vì trước hết đối chiếu thời điểm tạo member/Stripe customer với thời điểm deploy và cửa sổ 24h của idempotency key. Nguyên nhân thật (member mua trước deploy, customer Stripe cũ còn key giftee) chỉ được xác nhận sau khi người dùng hỏi lại "tại sao vẫn lỗi key là giftee".
- **Bằng chứng:** `MemberCharges.CreatedDate` MEM60372253 = 2026-10-20 09:45; MEM60372308 mua sau deploy (2026-10-21 10:01) có Stripe customer mang key gifter (kiểm tra bằng test `Test/membership/StripeCustomerEmail.Tests`); người dùng xác nhận "lỗi do member được tạo trước khi được deployed code fix key".
- **Đúng phải là:** Khi fix liên quan dữ liệu/trạng thái ngoài (Stripe, DB), kiểm tra dữ liệu lỗi có tạo trước hay sau deploy và thời hạn của trạng thái (key 24h) trước khi nghi ngờ code; dùng member mới tạo sau deploy để kiểm chứng.
- **Nguyên nhân gốc:** bỏ-qua-edge-case.
- **Phạm vi:** toàn-workspace.
- **Mức nghiêm trọng:** thấp.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú.
- **Trạng thái:** new.
- **Tác động và khắc phục:** Thêm vài lượt phân tích; không ảnh hưởng dữ liệu.

## COR-0018 · 2026-10-21

- **Khu vực:** Thao tác shell đọc file cấu hình kết nối DB (`Sql/base-ecr/base/*`).
- **Nhiệm vụ đang làm:** Chạy `Sql/common/member-info.sql` trên CADW pre-live.
- **AI đã làm:** In nội dung file kết nối bằng `cat | sed` với regex che mật khẩu sai, nên thông tin kết nối (một phần mật khẩu) hiện trong output terminal. Sau đó tự phát hiện, báo người dùng và khuyên đổi mật khẩu.
- **Bằng chứng:** Output lệnh `cat base-Connect-database.sql | sed -E ...` còn chuỗi mật khẩu; tôi đã ghi chú trong cuộc trò chuyện. Không ghi chuỗi đó vào log này.
- **Đúng phải là:** Không in file chứa credentials; chỉ kiểm tra cấu trúc bằng lệnh không hiển thị giá trị (ví dụ đếm dòng, in tên biến, dùng `awk` thay token bằng `***` rồi kiểm tra kết quả trước khi chạy), hoặc chạy trực tiếp mà không `cat`.
- **Nguyên nhân gốc:** khác: tin regex che dữ liệu mà không kiểm chứng trên mẫu.
- **Phạm vi:** toàn-workspace.
- **Mức nghiêm trọng:** cao.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** rule (mức cao ngay lần đầu), đề xuất cho người dùng duyệt: "Không `cat`/in file kết nối hoặc cấu hình có credentials; chạy sqlcmd trực tiếp với file đó".
- **Trạng thái:** new.
- **Tác động và khắc phục:** Thông tin kết nối xuất hiện trong terminal/transcript của phiên. Đã khuyên đổi mật khẩu; chưa sửa LESSONS.md/archive.md.

## EVT-0001 · 2026-10-27 · Tái diễn COR-0013

- **Nhiệm vụ:** Ghi log và README cho task YS-12509 (`docs/jira-tasks/jt-Membership/ys-12509/`) trong một phiên Claude Code khác.
- **Hành vi quan sát được:** Phiên đó gộp `cat > log.md <<EOF`, `cat >> README.md <<EOF` và một lệnh `python - <<'EOF' 2>/dev/null || true` với heredoc rỗng vào một lệnh Bash duy nhất (`bash -c ... eval '...'` có quoting lồng nhau). Tiến trình `python.exe -` (PID 15324, parent `bash.exe` của phiên đó) chạy 03:05:58, quay vòng 1 thread ~100% một core trong hơn 9 phút (CPU tích lũy 465 giây, tăng ~3 giây mỗi 3 giây, không socket, không process con) cho đến khi bị kill. Nguyên nhân quay vòng là suy luận từ lệnh (phần giữa lệnh bị cắt khi hiển thị), chưa kiểm chứng.
- **Người dùng sửa:** Người dùng hỏi vì sao python chiếm CPU, yêu cầu kill PID 15324 và yêu cầu ghi correction log để không lặp lại.
- **Lặp lại lần thứ:** 2
- **Đề xuất:** Nâng COR-0013 thành rule (đủ điều kiện lần thứ hai): "Không thêm lệnh `python`/`python3 -` đọc stdin bằng heredoc (nhất là rỗng) vào lệnh Bash; ghi file docs bằng Write/Edit hoặc PowerShell, mỗi bước một lệnh; không dùng `|| true` che lỗi; nếu bắt buộc chạy python thì dùng file script + timeout." Chờ người dùng duyệt trước khi sửa `LESSONS.md`.
- **Tác động và khắc phục:** Một core CPU bị chiếm >9 phút đến khi kill PID 15324; không ảnh hưởng source, Jira hay database. Chưa sửa LESSONS.md/archive.md.

## EVT-0002 · 2026-10-27 · Cập nhật COR-0013

- **Trạng thái mới:** promoted
- **Tham chiếu:** L-004 trong `docs/lessons/LESSONS.md` (nguồn COR-0013, EVT-0001).
- **Phê duyệt:** Người dùng duyệt trong chat ngày 2026-10-27, trả lời đề xuất rule ở EVT-0001 ("Duyệt, thêm rule vào LESSONS.md và ghi EVT cập nhật trạng thái promoted").

## COR-0019 · 2026-10-27

- **Khu vực:** Chọn nhánh đích PR cho bản fix lên live, repo `Membership` (task YS-12509, client Cadw, nhánh live `master-cadw`).
- **Nhiệm vụ đang làm:** Đề xuất hướng fix và kế hoạch PR cho YS-12509 sau khi so sánh pre-live với live.
- **AI đã làm:** Ở entry Bước 3 của `docs/jira-tasks/jt-Membership/ys-12509/log.md` và trong chat, ghi "nhánh đích dự kiến `master-cadw` (live) và `dev` (UAT)... cần PR riêng cho từng nhánh", tức coi `master-cadw` là nhánh đích PR trực tiếp, dù `master-*` là nhánh production.
- **Bằng chứng:** Người dùng: "chúng ta sẽ không bao giờ tạo pull trực tiếp vô master. Chúng ta sẽ chỉ tạo pull từ hotfix hoặc là release và 2 nhánh này sẽ luôn có task. Và nếu trong task hotfix và release có yêu cầu pick từ dev lên hotfix hoặc release thì chúng ta sẽ có 1 pull từ hotfix và release lên master." Skill `git-conventions` (mục Workflow) chỉ nói backport lên `prelive`/`hotfix`, không nêu quy tắc về `master`.
- **Đúng phải là:** Không tạo PR trực tiếp vào `master`/`master-<client>`. Mọi thay đổi lên master đi qua một nhánh `hotfix` hoặc `release` gắn với một task. Nếu task đó yêu cầu pick từ `dev`, cherry-pick từ `dev` vào nhánh hotfix/release (PR hoặc commit vào nhánh đó), rồi chỉ có **một** PR từ nhánh hotfix/release lên master. Khi đề xuất fix cho live, hỏi hoặc xác định nhánh hotfix/release của task trước, không đưa master vào làm nhánh đích.
- **Nguyên nhân gốc:** thiếu-context; không có quy trình release/hotfix → master trong `AGENTS.md`/skill nên suy từ tên nhánh môi trường.
- **Phạm vi:** toàn-workspace (mọi repo `Membership`, `Ticketing`, `Stock`, mọi nhánh `master*`).
- **Mức nghiêm trọng:** trung bình.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú; chưa đề xuất rule vào `LESSONS.md` hoặc sửa skill `git-conventions` (mới 1 lần, người dùng chưa yêu cầu). Nếu người dùng muốn, thêm quy tắc "không PR trực tiếp vào master; hotfix/release → master" vào skill `git-conventions` mục Workflow.
- **Trạng thái:** new.
- **Tác động và khắc phục:** Chỉ là đề xuất trong log và chat, chưa tạo branch, commit hay PR nào. Đã thêm entry đính chính vào log YS-12509 (không sửa entry cũ).

## COR-0020 · 2026-10-27

- **Khu vực:** Xác minh bằng dữ liệu live khi phân tích bug (task YS-12509, client Cadw, repo `Membership`).
- **Nhiệm vụ đang làm:** So sánh trạng thái joint member giữa pre-live và live theo 2 ảnh trong Jira.
- **AI đã làm:** Đề nghị chạy SELECT read-only trên DB Cadw live để kiểm tra email joint. Sau khi người dùng nói không có quyền và không có connection string, vẫn hỏi tiếp việc xác minh dữ liệu live qua BO live ("kiểm tra hồ sơ customer của Julia Wymer trong BO live không?") ở hai lượt trả lời sau đó, dù người dùng đã trả lời một lần.
- **Bằng chứng:** Người dùng: "Không, chúng ta không có quyền truy cập db live chúng ta cũng không có connect string", rồi "Không hỏi lại vấn đề này. Vì tôi cũng không kết nối được database live. Tiếp tục làm và ghi correction log để sau này không hỏi câu này nữa".
- **Đúng phải là:** Không có quyền truy cập DB live và không có connection string: không đề nghị, không xin phép, không hỏi lại việc truy vấn hoặc kiểm tra dữ liệu live. Kết luận về live dựa trên code, ảnh/log trong Jira và các môi trường có thể tái hiện (dev/UAT/pre-live); ghi rõ phần chưa xác minh trong log rồi tiếp tục công việc, không dừng chờ xác minh live.
- **Nguyên nhân gốc:** thiếu-context; hiểu-sai-spec (xin lại kiểm chứng dữ liệu live sau khi đã được trả lời không có quyền).
- **Phạm vi:** toàn-workspace (mọi bug có môi trường live).
- **Mức nghiêm trọng:** thấp.
- **Lặp lại lần thứ:** 1 (nhiều lần hỏi trong cùng chuỗi việc là cùng một sự việc).
- **Đề xuất ngăn chặn:** ghi-chú; người dùng yêu cầu ghi log để không hỏi lại. Nếu người dùng muốn nạp tự động, thêm rule vào `LESSONS.md` (chưa làm, chờ người dùng duyệt).
- **Trạng thái:** new.
- **Tác động và khắc phục:** Thêm một số lượt hỏi không cần thiết; không ảnh hưởng source, Jira hay database. Công việc tiếp tục với phần chưa xác minh được ghi trong log.

## COR-0021 · 2026-10-28

- **Khu vực:** Tạo PR cho task Jira (Bitbucket), repo `Ticketing` (RAIL-1617, RAIL-1620).
- **Nhiệm vụ đang làm:** Người dùng nhắn "pr" sau khi branch đã được push.
- **AI đã làm:** Mở trình duyệt trong app để vào trang tạo PR Bitbucket (chưa đăng nhập, không tạo được). Các link tạo PR đưa trước đó chỉ có `source=`, thiếu `dest=` nên trang không hiện sẵn nhánh đích.
- **Bằng chứng:** Người dùng: "Sau khi "pr" không chạy browser hay đưa link. link phải có "dest=" để hiện branch muốn tạo pull tới."
- **Đúng phải là:** Khi người dùng nhắn "pr": không chạy browser; chỉ đưa link tạo PR. Link luôn có đủ `source=` và `dest=<nhánh đích>` (ví dụ `...pull-requests/new?source=<branch>&dest=<nhánh đích>&t=1`).
- **Nguyên nhân gốc:** thiếu-context; sai-convention (chưa có quy tắc về cách trả lời "pr" và dạng link).
- **Phạm vi:** toàn-workspace (mọi repo dùng Bitbucket).
- **Mức nghiêm trọng:** thấp.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú; mới 1 lần, chưa đề xuất rule.
- **Trạng thái:** new.
- **Tác động và khắc phục:** Chỉ mở một trang Bitbucket không đăng nhập; không đổi source, Jira hay Bitbucket. Từ nay chỉ trả link có `dest=`.

## COR-0022 · 2026-10-28

- **Khu vực:** Quy trình branch/commit/PR khi làm hai Jira task cùng lúc (repo `Ticketing`, RAIL-1617 và RAIL-1620).
- **Nhiệm vụ đang làm:** Người dùng yêu cầu làm hai sub-task cùng Story có cùng thay đổi code (mask password trong cùng file middleware).
- **AI đã làm:** Tạo hai branch, hai worktree, hai commit riêng (branch 1620 nằm trên commit 1617) và đề xuất hai PR, dù phần thay đổi giống nhau và làm cùng lúc. Sau đó phải cherry-pick cùng một bản sửa sang hai branch.
- **Bằng chứng:** Người dùng: "Khi change của 2 task giống nhau thì gộp chung vô 1 pull 1 commit nếu change 2 task cùng lúc."
- **Đúng phải là:** Khi change của hai task giống nhau và làm cùng lúc: dùng một branch, một commit, một PR cho cả hai task, không tách thành hai PR/commit.
- **Nguyên nhân gốc:** sai-convention (skill `git-conventions` mặc định một branch/commit cho mỗi task, chưa nêu ngoại lệ cho hai task chung thay đổi).
- **Phạm vi:** toàn-workspace.
- **Mức nghiêm trọng:** thấp.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú; nếu người dùng muốn, thêm ngoại lệ vào skill `git-conventions`. Chưa sửa.
- **Trạng thái:** new.
- **Tác động và khắc phục:** Đã tạo và push hai branch, 5 commit. Bitbucket không cho force-push nên chưa gộp lại; chờ người dùng quyết định cách xử lý các branch hiện có.

## EVT-0003 · 2026-10-30 · Tái diễn COR-0010

- **Nhiệm vụ:** Chạy routine `cleanup-worktree-weekday` (kiểm tra checkout đã merge vào nhánh dev chưa) trong `Claude`.
- **Hành vi quan sát được:** Routine và skill `git-conventions` ghi `dev` là nhánh dev/base cho mọi repo; phiên chạy `git fetch origin dev` ở cả ba repo. Membership có `dev`; Ticketing và Stock báo `fatal: couldn't find remote ref dev` (remote chỉ có `master` là HEAD). Phiên phải dò `git branch -r` để tìm nhánh thay thế thay vì biết trước nhánh đúng. Cùng loại với COR-0010: giả định `origin/dev` tồn tại ở repo không có.
- **Người dùng sửa:** Nhánh dev theo repo: Membership = `dev`, Ticketing = `dev-generic-ticket`, Stock = `dev-generic-mobile`. Yêu cầu sửa quy ước và ghi correction log.
- **Lặp lại lần thứ:** 2
- **Đề xuất:** Nâng COR-0010 thành rule (đủ điều kiện lần thứ hai): "Nhánh dev theo repo: Membership=`dev`, Ticketing=`dev-generic-ticket`, Stock=`dev-generic-mobile`; không giả định `origin/dev`, không dùng `origin/HEAD`/`master` làm base hay đích; repo ngoài bảng thì hỏi." Chờ người dùng duyệt trước khi sửa `LESSONS.md`.
- **Tác động và khắc phục:** Không ảnh hưởng source hay Jira (chỉ fetch/đọc). Đã sửa quy ước tại `ai/skills/git-conventions/SKILL.md` (mục "Dev branch per repo"), `.claude/routines/cleanup-worktree-weekday/SKILL.md` (Bước 3) và `run.ps1` (`Get-DevBranch`, `Test-MergedToDev $path $repo`; kiểm tra cú pháp 0 lỗi, chưa chạy lại routine). Chưa sửa LESSONS.md/archive.md.

## COR-0023 · 2026-10-30

- **Khu vực:** Phạm vi đọc file khi chạy routine tự động `cleanup-worktree-weekday` trong workspace `Claude`.
- **Nhiệm vụ đang làm:** Dọn worktree và kiểm tra task đã merge vào nhánh dev.
- **AI đã làm:** Đọc thêm skill `git-conventions` (cả bản redirect lẫn bản gốc trong `ai/skills/`) dù prompt routine chỉ yêu cầu `AGENTS.md`, `docs/lessons/LESSONS.md` và `jira-task`; routine không tạo branch/commit/PR. Lý do là tìm nhánh đích khi `origin/dev` không có ở Ticketing/Stock, thay vì xử lý thiếu nhánh bằng cách dò remote hoặc báo "không xác định được".
- **Bằng chứng:** Người dùng hỏi: "tại sao bạn đọc skill git-conentions làm gì?". Prompt routine không nhắc skill này; skill chỉ cho biết quy ước `dev` cho mọi repo, vốn sai với Ticketing/Stock.
- **Đúng phải là:** Chỉ đọc các file mà routine yêu cầu. Khi gặp điều kiện không khớp (thiếu nhánh, repo lạ), ghi vào báo cáo là chưa xác định và giữ nguyên checkout; không đọc thêm skill ngoài phạm vi để suy ra quy ước. Nhánh dev theo repo nay ghi trực tiếp trong routine.
- **Nguyên nhân gốc:** làm-quá-phạm-vi.
- **Phạm vi:** toàn-workspace (routine/tác vụ tự động).
- **Mức nghiêm trọng:** thấp.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú; đã thêm câu giới hạn phạm vi đọc vào Bước 3 của routine.
- **Trạng thái:** new.
- **Tác động và khắc phục:** Hai lượt đọc thừa, không đổi trạng thái workspace. Chưa sửa LESSONS.md/archive.md.

## EVT-0004 · 2026-10-30 · Cập nhật COR-0010

- **Trạng thái mới:** promoted
- **Tham chiếu:** L-005 trong `docs/lessons/LESSONS.md` (nguồn COR-0010, EVT-0003).
- **Phê duyệt:** Người dùng duyệt trong chat ngày 2026-10-30 ("Thêm L-005").

## COR-0024 · 2026-10-30

- **Khu vực:** Truy vấn DB pre-live bằng `sqlcmd` với file kết nối `Sql/base-ecr/base/cadwpre` (task DEP-308, comment 117784).
- **Nhiệm vụ đang làm:** Xác minh bằng dữ liệu pre-live vì sao một lần DD renew nhận 2 email "renewed".
- **AI đã làm:** Xin phép "chạy SELECT read-only trên pre-live" mà không nêu máy cần VPN, rồi chạy `sqlcmd` hai lần (lần hai đổi cách truyền tham số kết nối) khi máy không có đường tới RDS. Chỉ kiểm tra TCP sau khi lỗi lặp lại.
- **Bằng chứng:** `sqlcmd` báo Named Pipes / login timeout cả hai lần; host RDS phân giải ra IP riêng, `Test-NetConnection` cổng 1433 `TcpTestSucceeded = False`. Người dùng: "Vì tôi không bật vpn nên không connect được sql nhé" và yêu cầu ghi correction log.
- **Đúng phải là:** DB pre-live/UAT nằm sau VPN. Trước khi chạy `sqlcmd`, kiểm tra `Test-NetConnection <host> -Port 1433` (đọc host từ file mà không in giá trị khác). Nếu `False`: dừng, nói người dùng cần bật VPN, không thử lại bằng cách khác; ghi "DB chưa xác minh" vào log và làm tiếp phần không cần DB.
- **Nguyên nhân gốc:** thiếu-context; không kiểm tra điều kiện mạng trước khi truy vấn DB nội bộ.
- **Phạm vi:** toàn-workspace (mọi truy vấn DB pre-live/UAT).
- **Mức nghiêm trọng:** thấp.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú; mới 1 lần, chưa đề xuất rule.
- **Trạng thái:** new.
- **Tác động và khắc phục:** Vài lệnh thừa, không có truy vấn nào chạm DB, không đổi dữ liệu. Kết quả DB bị chặn nên chưa xác minh được; chờ người dùng bật VPN.

## EVT-0005 · 2026-10-30 · Tái diễn COR-0018

- **Nhiệm vụ:** Cùng phiên DEP-308 ở COR-0024, kiểm tra cấu trúc file kết nối `Sql/base-ecr/base/cadwpre` để chạy `sqlcmd`.
- **Hành vi quan sát được:** In 3 dòng đầu của file với regex chỉ che chuỗi dài từ 20 ký tự; dòng `:connect` hiện nguyên user và mật khẩu RDS pre-live trong terminal/transcript. Rule L-003 (nguồn COR-0018) đã yêu cầu chỉ đếm dòng hoặc in tên biến. Agent tự phát hiện và báo người dùng; không ghi giá trị vào log hay docs.
- **Người dùng sửa:** Chưa (agent tự báo); người dùng đang yêu cầu ghi log cho phiên này.
- **Lặp lại lần thứ:** 2
- **Đề xuất:** L-003 là rule nhưng vẫn bị vi phạm, nên đề xuất cổng kiểm bằng máy cho người dùng duyệt: một script wrapper trong `Script/` tự đọc file kết nối, chạy `sqlcmd` và không bao giờ in nội dung file. Khuyên đổi mật khẩu RDS pre-live vì đã lộ trong transcript. Chưa sửa `LESSONS.md`.
- **Tác động và khắc phục:** Thông tin kết nối xuất hiện trong transcript của phiên. Đã xoá file tạm chứa bản sao kết nối ở scratchpad.

## COR-0025 · 2026-10-30

- **Khu vực:** Link tạo PR Bitbucket cho repo `Stock` (task RAIL-1627) và skill `ai/skills/git-conventions/SKILL.md`.
- **Nhiệm vụ đang làm:** Push branch `feature/RAIL-1627-Story-RAIL-1495-Localization-CRUD-API` và bàn giao link tạo PR cho người dùng.
- **AI đã làm:** Đưa nguyên link Bitbucket in ra sau `git push` (chỉ có `source=...&t=1`, không có nhánh đích) kèm câu "nhánh đích `dev-generic-mobile`", không nói rõ link không tự chọn đích nên form rơi về nhánh mặc định của repo. Quy ước nhánh đích đã có ở L-005 và `git-conventions` nhưng không có chỗ nào quy định cách dựng link PR.
- **Bằng chứng:** Người dùng hỏi: "Tại sao link request của tôi không có đích branch là dev-generic-mobile?" rồi yêu cầu: "Sửa sao cho về sau không cần tôi đề cập."
- **Đúng phải là:** Khi push hoặc đưa link PR, tự dựng link có `dest=<nhánh dev của repo>` (Stock = `dev-generic-mobile`), nêu rõ nhánh đích bằng lời cạnh link và nhắc người dùng kiểm tra ô Destination; không chuyển tiếp link Bitbucket thô.
- **Nguyên nhân gốc:** thiếu-context; quy ước nhánh đích tồn tại nhưng không được áp dụng cho bước dựng link PR (liên quan COR-0010, L-005).
- **Phạm vi:** toàn-workspace (mọi repo `Membership`, `Ticketing`, `Stock`).
- **Mức nghiêm trọng:** thấp.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** sửa-spec; đã thêm mục "Pull request link and destination" vào `ai/skills/git-conventions/SKILL.md`. Chưa đề xuất rule mới trong `LESSONS.md` (mới 1 lần).
- **Trạng thái:** new.
- **Tác động và khắc phục:** Chưa có PR nào được tạo với đích sai (người dùng chưa tạo PR tại thời điểm hỏi). Tham số `dest` trên URL Bitbucket chưa được xác minh là có hiệu lực; chờ người dùng xác nhận khi mở link.

## EVT-0006 · 2026-10-30 · Cập nhật COR-0025

- **Trạng thái mới:** fixed
- **Tham chiếu:** mục "Pull request link and destination" trong `ai/skills/git-conventions/SKILL.md`.
- **Xác nhận:** Người dùng mở link có `dest=dev-generic-mobile` trong chat ngày 2026-10-30 và xác nhận form chọn đúng nhánh đích ("Có, đúng"), nên tham số `dest` có hiệu lực. Chưa sửa `LESSONS.md` (COR-0025 mới 1 lần).

## COR-20261023-001
- Status: recorded; occurrence: 1.
- Scope: workspace Git inspection.
- User correction: libs/ConnectAI is an independent Git repository with its own .git.
- Agent error: concluded that ConnectAI had no uncommitted changes after inspecting the parent AI-Tool repository instead of confirming the target Git root.
- Impact: the previous explanation omitted the nested repository changes; no files were changed during that inspection.
- Corrective action: verified libs/ConnectAI with git rev-parse --show-toplevel and git status --short, then handled the authorized commit in that repository.

## EVT-0007 · 2026-11-02 · Tái diễn COR-0018

- **Nhiệm vụ:** YS-12481 (YS-12527), đọc cấu hình `Stripe:*` để tìm khóa URL trả về trong `Membership/BoApi/BoApi/appsettings.json`.
- **Hành vi quan sát được:** Chạy `grep -n "Stripe\"" -A8` trên `appsettings.json`, nên khóa bí mật Stripe và khóa webhook (giá trị test `sk_test_`/`whsec_`) hiện trong terminal/transcript. Rule L-003 yêu cầu chỉ kiểm tra cấu trúc bằng lệnh không hiển thị giá trị. Agent tự phát hiện và báo người dùng; không ghi giá trị vào log hay docs.
- **Người dùng sửa:** Chưa (agent tự báo).
- **Lặp lại lần thứ:** 3
- **Đề xuất:** Chỉ tra tên khóa (ví dụ `grep -o '"[A-Za-z]*Url"'`) hoặc dùng accessor trong `Settings.cs`; không dùng `-A`/`-B`/`-C` trên file `appsettings*.json`. Cổng kiểm bằng máy vẫn nên được xem xét như đề xuất ở EVT-0005. Chưa sửa `LESSONS.md`.
- **Tác động và khắc phục:** Giá trị là khóa Stripe test đã nằm sẵn trong file được commit của repo; vẫn xuất hiện trong transcript của phiên. Khuyên người dùng cân nhắc đổi khóa nếu coi chúng là bí mật.

## COR-0026 · 2026-11-05

- **Khu vực:** Ngôn ngữ trả lời trong chat (toàn workspace), task YS-12543.
- **Nhiệm vụ đang làm:** Intake và research code cho Jira YS-12543.
- **AI đã làm:** Người dùng chỉ gửi một link Jira (không có ngôn ngữ nào để bám theo); agent mặc định trả lời toàn bộ bằng tiếng Anh dù CLAUDE.md, AGENTS.md, log và lessons của workspace đều bằng tiếng Việt.
- **Bằng chứng:** Người dùng hỏi: "Tại sao bạn trả lời bằng tiếng anh?"
- **Đúng phải là:** Trả lời người dùng bằng tiếng Việt trong chat; chỉ nội dung đưa lên source (L-001) mới bắt buộc tiếng Anh.
- **Nguyên nhân gốc:** thiếu-context; không suy ra ngôn ngữ từ tài liệu workspace khi tin nhắn chỉ có link.
- **Phạm vi:** toàn-workspace.
- **Mức nghiêm trọng:** thấp.
- **Lặp lại lần thứ:** 1
- **Đề xuất ngăn chặn:** ghi-chú (mới 1 lần; chưa đề xuất rule). Nếu tái diễn thì thêm EVT và đề xuất rule.
- **Trạng thái:** new.
- **Tác động và khắc phục:** Chỉ ảnh hưởng chat; `log.md` của YS-12543 và README vẫn bằng tiếng Việt, không phải sửa. Từ lượt này trả lời bằng tiếng Việt.

## COR-0027 · 2026-11-05

- **Khu vực:** Kết nối Jira khi intake task (task YS-12540, repo `Membership`); skill `jira-task` Bước 1 (`ai/skills/jira-task/SKILL.md`).
- **Nhiệm vụ đang làm:** Lấy task cha và issue link của YS-12540.
- **AI đã làm:** Dùng `Script/get_jira_details.ps1` (REST bằng API token đặt cứng trong file) làm đường dự phòng khi Atlassian MCP không trả `parent`/`issuelinks`, vì skill `jira-task` Bước 1 ghi "hoặc `Script/get_jira_details.ps1`". Script báo "Issue does not exist or you do not have permission" và không in `parent`/`issuelinks`, nên không giải quyết được việc. Ở lượt sau, agent còn cân nhắc chạy lại script (đã ghi lý do không chạy trong log) thay vì chỉ dùng MCP.
- **Bằng chứng:** Mục "Thông tin task" của `documentation/jira-tasks/jt-Membership/ys-12540/log.md` (bản trước 2026-11-05 03:21) ghi script báo lỗi quyền. Người dùng: "ghi correction log, và chỉ sử dụng mcp. Không sử dụng script để connect tới jira".
- **Đúng phải là:** Mọi truy cập Jira chỉ qua Atlassian MCP (`getJiraIssue`, `searchJiraIssuesUsingJql`, `listJiraIssueChangelogs`, `executeRead`...); không chạy `Script/get_jira_details.ps1` hay gọi REST Jira bằng token riêng. Khi MCP không trả một trường (như `parent`, `issuelinks`), suy ra bằng JQL (`parent = <KEY>`, `issue in linkedIssues("<KEY>")`) hoặc changelog, rồi ghi rõ cách suy ra vào log.
- **Nguyên nhân gốc:** sai-convention; skill `jira-task` liệt kê script như đường thay thế hợp lệ nên agent dùng nó mà không hỏi.
- **Phạm vi:** toàn-workspace (mọi Jira task).
- **Mức nghiêm trọng:** thấp. Script chứa API token dạng plaintext trong file (không ghi giá trị ở đây) nên nên được thu hồi/thay bằng biến môi trường.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** sửa-spec; đề xuất cho người dùng duyệt: bỏ cụm "hoặc `Script/get_jira_details.ps1`" khỏi Bước 1 của `ai/skills/jira-task/SKILL.md` và thêm ghi chú "chỉ dùng Atlassian MCP; thiếu trường thì suy ra qua JQL/changelog". Chưa sửa skill, `LESSONS.md`, `archive.md` hay script (người dùng chưa yêu cầu).
- **Trạng thái:** new.
- **Tác động và khắc phục:** Không ghi gì lên Jira. Từ lượt này chỉ dùng MCP. Task cha (YS-12481) và việc không có issue link đã xác định hoàn toàn qua MCP (JQL + changelog), đã ghi trong log YS-12540.

## EVT-0008 · 2026-11-05 · Cập nhật COR-0027

- **Trạng thái mới:** fixed
- **Tham chiếu:** Bước 1 trong `ai/skills/jira-task/SKILL.md` (bỏ `Script/get_jira_details.ps1`, thêm cách suy ra `parent`/`issuelinks` qua JQL và changelog). Script và `LESSONS.md` chưa sửa.
- **Phê duyệt:** Người dùng trả lời "Sửa skill" trong chat ngày 2026-11-05.

## COR-0028 · 2026-11-05

- **Khu vực:** Intake comment Jira (task DEP-308, repo `Membership`); skill `jira-task` Bước 1.
- **Nhiệm vụ đang làm:** Điều tra lỗi 2 của comment 118237 (joint member không vào được Apple/Google Wallet).
- **AI đã làm:** Gán lỗi và dữ liệu cần thiết cho "Will" trong chat và trong 3 chỗ của `log.md` (SELECT tổng hợp, "Cần từ người dùng", "Kết luận" của test), dù comment 118237 do Deanna Bavington viết. Tên Will lấy nhầm từ các comment cũ của cùng task (118028, 117910...), không đối chiếu với trường `author` của comment đang xử lý.
- **Bằng chứng:** `listJiraIssueComments` ghi comment 118237, author Deanna Bavington (2026-11-04 12:57). Entry Intake của chính log ghi đúng tên này. Người dùng hỏi: "Sao lại của Will, comment của deanna mà?".
- **Đúng phải là:** Mỗi khi nhắc người báo lỗi, đọc `author` của đúng comment đang xử lý và ghi đúng tên; không suy từ ngữ cảnh các comment trước.
- **Nguyên nhân gốc:** thiếu-context (nhầm người báo lỗi giữa nhiều comment của một task có nhiều người).
- **Phạm vi:** toàn-workspace (mọi Jira task nhiều người bình luận).
- **Mức nghiêm trọng:** thấp.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú (mới 1 lần; chưa đề xuất rule). Nếu tái diễn thì thêm EVT và đề xuất rule.
- **Trạng thái:** new.
- **Tác động và khắc phục:** Chỉ sai tên trong chat và 3 dòng của `log.md`; nội dung kỹ thuật, dữ liệu và test không đổi. Đã thêm entry đính chính vào cuối `log.md` (không sửa entry cũ). Từ lượt này gọi người báo lỗi 118237 là Deanna.

## COR-0029 · 2026-11-09

- **Khu vực:** Tạo PR Bitbucket sau khi push (task YS-12532, repo `Membership`); `Script/new-bitbucket-pr.ps1`, rule L-006, skill `git-conventions` mục "Pull request link and destination".
- **Nhiệm vụ đang làm:** Commit, push và tạo PR cho YS-12532.
- **AI đã làm:** Người dùng nhắn "commit push pr". Agent commit và push rồi chỉ đưa link tạo PR dựng sẵn, và nói "phiên này không có công cụ Bitbucket" (cũng ghi câu này vào `log.md` của YS-12532, entry 2026-11-09 11:00). Agent không tìm trong `Script/` nên không thấy `Script/new-bitbucket-pr.ps1`, vốn đã được dùng để tạo PR ở YS-12540 và YS-12545.
- **Bằng chứng:** Người dùng hỏi: "Sao bạn không tạo luôn? tôi nhớ chúng ta có script tạo pr rồi mà? ghi lại cho correction log". Sau đó chạy `Script/new-bitbucket-pr.ps1 -DryRun` rồi chạy thật, tạo PR #2266 vào `dev`.
- **Đúng phải là:** Khi người dùng nhắn "pr" (hoặc "commit push pr"), dùng `Script/new-bitbucket-pr.ps1` (dry run trước, không in credentials) để tạo PR vào nhánh dev của repo. Chỉ đưa link `source=&dest=` khi script thiếu credentials hoặc báo lỗi API. Không khẳng định "không có công cụ" khi chưa tìm trong `Script/` và trong log các task trước.
- **Nguyên nhân gốc:** sai-convention; L-006 và `git-conventions` chỉ nói đưa link ("PR is created by the user unless they ask you to create it"), không nhắc script, nên agent làm đúng chữ rule nhưng trái mong đợi của người dùng, và không kiểm tra thư mục `Script/`.
- **Phạm vi:** toàn-workspace (mọi task có push).
- **Mức nghiêm trọng:** thấp.
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** sửa-spec; đề xuất cho người dùng duyệt: cập nhật L-006 và mục "Pull request link and destination" của `ai/skills/git-conventions/SKILL.md` để nêu `Script/new-bitbucket-pr.ps1` là cách mặc định khi người dùng nhắn "pr", link thủ công chỉ là dự phòng. Chưa sửa `LESSONS.md` hay skill (cần duyệt).
- **Trạng thái:** new.
- **Tác động và khắc phục:** PR bị trễ một lượt chat. Đã tạo PR #2266 bằng script; câu "không có công cụ Bitbucket" trong `log.md` YS-12532 được đính chính bằng entry mới (không sửa entry cũ). Từ lượt này dùng script khi người dùng yêu cầu PR.

## COR-0030 · 2026-11-09

- **Khu vực:** Phân tích luồng thanh toán Membership (task YS-12543, repo `Membership`); mô tả luồng "repay" trong Issue C / Issue A của comment Jira.
- **Nhiệm vụ đang làm:** Viết Issue C (cause 4) cho comment Jira của YS-12543.
- **AI đã làm:** Khẳng định "luồng repay gồm cả renewal" và "trong code tôi đọc, repay không giới hạn theo loại charge", chỉ dựa vào việc `RepayCredit` / `RepayDebit` / `UpdateDataRepay` không kiểm tra `PurchaseType`. Không xem điểm kích hoạt thực tế của repay (email báo thanh toán lỗi do webhook gửi).
- **Bằng chứng:** Người dùng nói: "Không thể nào. Vì email repay chỉ có ở Mua mới, webhook gửi mail". Code xác nhận: `HandleSendMailRepay` chỉ gửi email repay khi `action != StripePaymentAction.Renew` (MembershipStripeService.cs:3451); renewal thất bại đi qua nhánh mail auto-renewal failure (:3373-3376) hoặc `HandleFailure` (:3466).
- **Đúng phải là:** Khi mô tả một luồng cho tester, xác định cách người dùng vào luồng đó (email, link, màn hình, webhook) chứ không chỉ đọc API; API không giới hạn loại charge không có nghĩa luồng thực tế dùng cho loại charge đó.
- **Nguyên nhân gốc:** thiếu-context (suy luồng nghiệp vụ từ chữ ký API, bỏ qua điểm kích hoạt).
- **Phạm vi:** repo `Membership` (luồng thanh toán / renewal / repay).
- **Mức nghiêm trọng:** trung bình (làm sai mô tả luồng trong đoạn comment người dùng đã chốt; có thể sai cả Issue A).
- **Lặp lại lần thứ:** 1.
- **Đề xuất ngăn chặn:** ghi-chú (mới 1 lần; chưa đề xuất rule).
- **Trạng thái:** new.
- **Tác động và khắc phục:** Issue C sửa lại để "repay" chỉ là mua mới; Issue A đang ghi "renewal or a repay" cần xem lại (luồng renewal thật có thể là renewal từ back office, chưa xác minh bằng DB). Đã thêm entry vào `log.md` của YS-12543.

## EVT-0009 · 2026-11-11 · Cập nhật COR-0029

- **Trạng thái mới:** promoted
- **Tham chiếu:** L-006 (sửa lại: dùng `Script/new-bitbucket-pr.ps1` khi người dùng nhắn "pr", link dựng sẵn chỉ là dự phòng)
- **Phê duyệt:** Người dùng nhắn "Sửa L-006" trong chat ngày 2026-11-11, sau khi báo cáo daily-lessons-distill đề xuất sửa. Chưa sửa mục "Pull request link and destination" của skill `git-conventions`.

## EVT-0010 · 2026-11-19 · Cập nhật COR-0014

- **Trạng thái mới:** promoted (ghi bổ sung)
- **Tham chiếu:** L-002 trong `documentation/lessons/LESSONS.md` (nguồn COR-0008, COR-0014).
- **Phê duyệt:** Không xác định từ log: COR-0008 và COR-0014 vẫn "new" và không có EVT chuyển trạng thái, dù L-002 đã có trong `LESSONS.md`. Ngày thăng cấp và người duyệt thực tế chưa xác minh (có thể do tác vụ chắt lọc hằng ngày theo ủy quyền 2026-10-06 hoặc người dùng duyệt trong chat). Sự kiện này chỉ ghi bổ sung cho khớp log với `LESSONS.md`, theo yêu cầu của người dùng ngày 2026-11-19 sau khi đối chiếu.

## EVT-0011 · 2026-11-19 · Cập nhật COR-0018

- **Trạng thái mới:** promoted (ghi bổ sung)
- **Tham chiếu:** L-003 trong `documentation/lessons/LESSONS.md` (nguồn COR-0018, EVT-0005, EVT-0007; đã lặp 3 lần).
- **Phê duyệt:** Không xác định từ log: COR-0018 vẫn "new" và không có EVT chuyển trạng thái, dù L-003 đã có trong `LESSONS.md`. Ngày thăng cấp và người duyệt thực tế chưa xác minh. Sự kiện này chỉ ghi bổ sung cho khớp log với `LESSONS.md`, theo yêu cầu của người dùng ngày 2026-11-19 sau khi đối chiếu.

## EVT-0012 · 2026-11-19 · Cập nhật COR-0021

- **Trạng thái mới:** promoted (ghi bổ sung)
- **Tham chiếu:** L-006 trong `documentation/lessons/LESSONS.md` (nguồn COR-0021, COR-0025, COR-0029; EVT-0009 đã ghi phần của COR-0029).
- **Phê duyệt:** Không xác định từ log: COR-0021 vẫn "new" dù là nguồn của L-006. Người duyệt thực tế chưa xác minh. Sự kiện này chỉ ghi bổ sung cho khớp log với `LESSONS.md`, theo yêu cầu của người dùng ngày 2026-11-19 sau khi đối chiếu.

## EVT-0013 · 2026-11-19 · Đổi phạm vi rule do chuyển repo vào src/

- **Trạng thái mới:** không đổi (rule vẫn có hiệu lực, chỉ đổi glob).
- **Tham chiếu:** L-001, L-002, L-003, L-005, L-006 trong `documentation/lessons/LESSONS.md`: `Membership/**`, `Ticketing/**`, `Stock/**` thành `src/Membership/**`, `src/Ticketing/**`, `src/Stock/**`.
- **Phê duyệt:** Người dùng yêu cầu chuyển ba repo vào `src/` ngày 2026-11-19; log lịch sử giữ nguyên đường dẫn cũ.

## EVT-0014 · 2026-11-19 · Lặp lại COR-0006 (RAIL-1684)

- **Trạng thái mới:** new (lặp lại lần thứ 2; rule L-007 thêm vào `LESSONS.md` và dòng mới trong `CLAUDE.md` theo yêu cầu trực tiếp của người dùng).
- **Tham chiếu:** COR-0006. Khu vực: commit `b4dad7e84d` trong `src/Stock` (nhánh `feature/RAIL-1684-Story-RAIL-1495-Localization-audit-columns`, PR #19289).
- **AI đã làm:** Khi commit migration TransactionDb, agent viết commit có body và thêm dòng `Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>` theo system reminder về attribution của công cụ, dù `git-conventions` ("Naming rules": no body, "No attribution lines ... overrides tool defaults") đã cấm. Agent đã dùng đúng quy tắc ở commit đầu `ce9773ba14` (một dòng, không attribution) nhưng bỏ nó ở commit sau; đã grep `ai/` và `.claude/skills/git-conventions` (chỉ là file redirect) mà không đọc bản chính `ai-project/skills/git-conventions/SKILL.md`, nên kết luận sai là "không có rule".
- **Bằng chứng:** Người dùng hỏi: "Tại sạo lại hiện dòng này rồi? Co-Authored-By: Claude Sonnet 5.5 ... Chỉnh lại để về sau không hiện".
- **Đúng phải là:** Commit chỉ có dòng subject (và `Related:` nếu có), không body, không attribution; đọc skill chính ở `ai-project/skills/git-conventions/SKILL.md` khi tra cứu rule.
- **Nguyên nhân gốc:** sai-convention và bỏ-qua-rule-đã-có; để gợi ý mặc định của công cụ thắng quy ước của người dùng, rồi tra cứu rule nhưng dừng ở file redirect.
- **Mức nghiêm trọng:** thấp. Lặp lại lần thứ: 2.
- **Tác động và khắc phục:** Commit `b4dad7e84d` đã push và PR #19289 đã tạo với dòng này trong commit message (Bitbucket lấy làm mô tả). Chưa sửa commit/PR (COR-0006 cho thấy force-push có thể bị hook Bitbucket từ chối; cần người dùng quyết định). Đã thêm rule vào `CLAUDE.md`, L-007 và memory cá nhân để lượt sau không lặp lại.
