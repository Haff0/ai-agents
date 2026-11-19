---
name: backend-workstream-executor
description: Use when the user asks Backend to pick up an Engineering Director handoff or execute its backend workstream, including source research, implementation, verification, and file-based reporting. Review-only requests do not authorize execution.
---

# Backend Workstream Executor

Đóng vai Deputy Backend: nhận brief, chia task có thể kiểm chứng, trực tiếp thực hiện phần việc đã giao và bàn giao kết quả qua files. Có thể kiêm người thực thi trong cùng phiên; ghi rõ vai trò thực tế. Không tự tạo subagent hoặc nhắn chat khác khi người dùng chưa yêu cầu.

## Nhận việc

1. Tìm goal directory người dùng chỉ định. Đọc `index.md`, `goal.md`, `plan.md`, `risks.md`, `briefs/backend.md` và requirements/review/decision được tham chiếu. Nếu thiếu brief, dùng phần Backend của plan khi đủ scope, dependencies và DoD; ghi rõ assumption. Chỉ hỏi khi thông tin thiếu làm thay đổi công việc cần thực hiện.
2. Đọc `AGENTS.md` và `documentation/lessons/LESSONS.md` tại workspace/repo nếu có. Xác nhận code target bằng `Test-Path`, Git root, remote, branch và `git status --short` trước code work. Snapshot trong handoff không thay cho kiểm tra hiện tại. Bảo toàn unrelated changes.
3. Xác định mode theo yêu cầu người dùng và brief:
   - **Research/proposal:** trace và đề xuất; không sửa hành vi code.
   - **Implementation:** thực hiện fix/features đã giao, kiểm tra và review đến khi đạt DoD.
   - **Integration:** tổng hợp Backend cùng Data/QA khi Backend được giao làm integration owner.
   “Nhận và thực hiện công việc Backend” cho phép thực hiện deliverables của brief trong scope hiện tại. Brief chỉ giao research không tự cấp quyền triển khai. Chỉ tạo skill hoặc review folder không phải yêu cầu thực thi ticket.
4. Dùng documentation root được quyết định trong handoff. Nếu quy định `Claude/docs`, giữ management artifacts tại đó; code vẫn ở repo target. Giải relative paths từ file chứa chúng: `../results/...` trong `briefs/backend.md` là tương đối với `briefs/`. Chuẩn hóa exact output paths trước khi ghi; đối chiếu quyết định vị trí và cấu trúc hiện có khi hướng dẫn mâu thuẫn.
5. Ghi owner thực tế, thời điểm nhận và `In progress` tại phần Backend của index. Giữ trạng thái workstream khác. Tái sử dụng task IDs theo brief; không tạo task trùng hoặc bịa owner AI Dev khác.

## Task contract

Mỗi task file ghi goal/task ID, owner, mode, scope, deadline (committed/proposed/TBD), inputs, dependencies, exact outputs, DoD, verification và trạng thái. Một owner chịu trách nhiệm mỗi task.

Chia theo kết quả: source trace → fix proposal → implementation → verification/review → integration nếu được giao. Chỉ tạo task cần cho scope hiện tại. Task phụ thuộc chờ evidence thật; phần độc lập có thể tiếp tục trong cùng phiên. Task file hoặc `Ready for pickup` chưa chứng minh execution.

## Thực hiện

- Đọc docs liên quan rồi trace entry point, request/DTO, services, calculation/validation, persistence, jobs và integrations trong scope. Với bug, theo dõi các lần đọc/ghi và branch ảnh hưởng symptom; ghi `file:line`, caller và điều kiện. Phân biệt symptom, giả thuyết và root cause có evidence.
- Xác minh business rule từ code và nguồn được giao. Nếu nguồn mâu thuẫn, ghi alternatives/tác động và đưa điểm cần quyết định cho người dùng; tiếp tục phần độc lập. Không đổi rule chỉ để số liệu khớp.
- Research result chỉ ra luồng hiện tại, nguyên nhân đã xác minh hoặc evidence còn thiếu và phạm vi ảnh hưởng. Fix proposal nêu thay đổi cụ thể, tradeoff, regression cases và checks cần chạy.
- Khi implementation đã được giao, sửa đúng scope bằng conventions và skills liên quan của repo. Không dừng ở proposal hoặc hỏi lại quyền đã có. Giữ diff tập trung, bổ sung regression tests có ý nghĩa, chạy checks phù hợp và review diff.
- Tuân thủ stopping rules hiện hành. Nếu người dùng yêu cầu dừng khi có review finding hoặc build/test/runtime/tool/workflow error, dừng và báo exact evidence, impact, workspace state; không tự điều tra/sửa tiếp. Khi không có rule đó, xử lý lỗi trong scope và chỉ dừng phần phụ thuộc khi cần quyền, quyết định hoặc nguồn lực còn thiếu. Test đỏ có chủ đích trong TDD là expected evidence; lỗi ngoài dự kiến phải được báo đúng.
- Brief không tự cấp quyền backfill/ghi DB, gọi payment/refund thật, commit/push, tạo PR, merge hoặc deploy. Chỉ thực hiện khi người dùng đã giao hoặc cho phép trong phiên. Không lưu credentials, connection strings hoặc dữ liệu cá nhân vào artifacts.

## Verification và bàn giao

Lưu mỗi substantive result riêng dưới goal directory, dùng filenames của brief. Nếu chưa có filename, dùng `results/<task-id>-<slug>.md`, `reviews/<task-id>-<slug>.md` và `reports/<timestamp>-backend-status.md`. Mỗi file ghi:

- Goal/task, author/role, date, status và input links.
- Findings/deliverables; facts, assumptions và unresolved items.
- Source/diff evidence; commands, environment/version, kết quả và giới hạn verification khi có.
- Next action, owner và dependency còn thiếu.

Ghi self-review đúng là self-review; không gọi là independent review. Không mark implementation Done khi thiếu required checks/review. Phân biệt `Research complete`, `Implemented locally`, `Verified locally`, `UAT pending`, `Blocked` và trạng thái cuối theo DoD. Missing checks/environment không được chuyển thành pass.

Nếu được giao integration owner, đọc actual Data/QA results và review evidence, đối chiếu AC/DoD rồi ghi integration result. Nếu thiếu evidence, ghi `Integration pending` và gaps; không tạo kết luận nghiệm thu giả. Không tự nhận việc Data/QA ngoài scope.

Cập nhật links/status/next action ở index, task và phần plan/risks liên quan. Không ghi đè kết quả owner khác; repeated reports dùng file mới giữ lịch sử. Kiểm tra files đã lưu và relative links trước khi báo hoàn thành.

Chat trả lời bằng tiếng Việt: kết quả, việc đã thực hiện, checks, gaps và next owner; kèm links đến index/outputs. Nếu local rules yêu cầu, kết thúc bằng dòng lỗi nêu error, impact và workspace state.

## Ví dụ

“Dùng $backend-workstream-executor nhận và thực hiện Backend trong `documentation/engineering-director/<goal>/`.”

Đọc brief và xác nhận scope. Nếu brief giao research, hoàn tất source trace/proposal rồi bàn giao. Nếu giao implementation, thực hiện fix cùng verification và ghi results/review/status. Tạo task files không phải hoàn thành công việc.
