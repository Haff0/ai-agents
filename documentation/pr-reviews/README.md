# PR review logs

Mỗi pull request được review bằng skill [`pr-review`](../../ai-project/skills/pr-review/SKILL.md) có một thư mục `documentation/pr-reviews/pr-<Repo>/<số-PR>/` (chia theo repo như `jira-tasks/jt-<Repo>/`), ghi lại theo thứ tự: intake PR → nạp ngữ cảnh → review → bàn giao. Review lại cùng PR thì ghi tiếp vào log cũ.

Bắt đầu bằng `pwsh -NoProfile -File ai-project/skills/pr-review/scripts/Start-PrReview.ps1 -Url <link PR>` và kết thúc bằng `pwsh -NoProfile -File ai/tools/Finish-Task.ps1 -Source review -Id <số-PR> -Repo <Repo> ...`. Cột `Trạng thái` giữ ngắn gọn (tối đa 120 ký tự; chi tiết xem trong `log.md`).

```text
documentation/pr-reviews/pr-<Repo>/<số-PR>/
  log.md                  # nhật ký theo bước, append-only
  research/<nn>-<slug>.md # trace dài (tuỳ chọn)
```

| PR | Tiêu đề | Trạng thái | Log |
|----|---------|------------|-----|
