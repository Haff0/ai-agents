# Luồng agent hiện tại (as-built)

Vẽ từ code và các lần chạy thử trên máy này. Chưa nối gateway vào `ask-ai.ps1` hoặc `registry` (chỗ đó là thiết kế, không phải hiện trạng).

## 1. Hai đường gọi AI đang tồn tại song song

```mermaid
flowchart LR
    U([Bạn]) --> C["Claude<br/>(sếp, phiên tương tác)"]

    subgraph A["Đường A: hệ thống có sẵn"]
        AA["ask-ai.ps1<br/>(hỏi / review, chỉ đọc)"]
        AW["Invoke-AiWorker.ps1<br/>(sửa code trong worktree)"]
    end

    subgraph B["Đường B: agent-gateway (mới)"]
        S["serve :8765<br/>Task 'AgentGateway' tự chạy lúc đăng nhập"]
        IG["Invoke-Gateway.ps1"]
    end

    C -->|"brief, route review / read-large"| AA
    C -->|"brief, worktree riêng"| AW
    C -->|"việc song song, có policy"| IG
    IG -->|"HTTP 127.0.0.1 + token"| S

    AA --> X1["codex / codex-work / codex-agent / agy / claude"]
    AW --> X1
    S --> X2["Codex x3, agy, Pollinations, Groq,<br/>Mistral Vibe, OpenRouter, NVIDIA"]

    classDef main fill:#1f6feb,stroke:#58a6ff,color:#fff
    classDef new fill:#238636,stroke:#3fb950,color:#fff
    classDef old fill:#30363d,stroke:#8b949e,color:#e6edf3
    class C main
    class S,IG new
    class AA,AW,X1 old
```

## 2. Một request đi qua gateway

```mermaid
flowchart TD
    R["POST /run hoặc /fanout<br/>(combo, prompt, sensitivity)"] --> T{"Có bearer token?"}
    T -- không --> E401["401"]
    T -- có --> L{"Prompt quá dài?<br/>(MaxPromptChars 20000)"}
    L -- có --> P1["Chặn (403)"]
    L -- không --> Q["Quét secret:<br/>thấy khoá / mật khẩu thì nâng lên Secret"]
    Q --> RK["Xếp hạng các bước của combo<br/>(priority / round-robin / cost)"]
    RK --> ST{"Từng bước"}
    ST --> G{"Policy: mức nhạy cảm,<br/>hạn mức phút / ngày"}
    G -- vi phạm --> SK["Bỏ qua bước này"]
    G -- ổn --> CR{"Circuit đang mở?"}
    CR -- mở --> SK
    CR -- đóng --> RES["Đếm lượt gọi rồi gọi<br/>(auto:free thì tra model giá 0)"]
    RES -- thành công --> OK["Trả kết quả + ghi usage log<br/>(không ghi prompt)"]
    RES -- lỗi --> OP["Mở circuit theo loại lỗi<br/>rồi thử bước kế"]
    OP --> ST
    SK --> ST
    ST -- hết bước --> F["Thất bại (502)<br/>hoặc chặn hết (403)"]

    classDef ok fill:#238636,stroke:#3fb950,color:#fff
    classDef bad fill:#8e1519,stroke:#f85149,color:#fff
    classDef step fill:#30363d,stroke:#8b949e,color:#e6edf3
    class OK ok
    class E401,P1,F bad
    class Q,G,CR,RES,OP,SK step
```

## 3. Song song (`fanout`, tối đa 4 job một lúc)

```mermaid
sequenceDiagram
    participant C as Claude
    participant S as Gateway (1 state chung, có khoá)
    participant X as codex
    participant W as codex-work
    participant G as codex-agent
    participant P as Pollinations
    C->>S: fanout 4 job
    par job a (codex-pool)
        S->>X: alpha
    and job b (codex-pool)
        S->>W: bravo
    and job c (codex-pool)
        S->>G: charlie
    and job d (keyless, Public)
        S->>P: delta
    end
    X-->>S: ok
    W-->>S: ok
    G-->>S: ok
    P-->>S: ok
    S-->>C: 4 kết quả (đo được: 10,5 giây)
```

## 4. Việc nào đi đường nào (hiện trạng và gợi ý)

| Việc | Đường | Ghi chú |
|---|---|---|
| Intake ticket Jira, proposal, kết luận | Claude tự làm | Không giao đi |
| Tìm code, đọc, hỏi nhanh | `repo-explorer` hoặc `ask-ai.ps1` | Có audit chung |
| Review độc lập | `codex-reviewer` (khác họ với người viết) | Chỉ khi bạn đồng ý |
| Nhiều câu hỏi độc lập cùng lúc | Gateway `fanout` | Chia tải Codex nhiều tài khoản |
| Câu hỏi chung, không dữ liệu private | Gateway, `sensitivity public` | Mới được dùng tầng free |
| Sửa code | `Invoke-AiWorker.ps1`, mỗi worker một worktree | Gateway chưa tham gia |

Dữ liệu ticket và code private chỉ đi tới `claude-cli`, `codex*`, `agy` (mức Internal). Các tầng free chỉ nhận Public; prompt có secret bị chặn hoàn toàn.
