---
description: # Codebase Chunking + Vector Index Workflow
---

# Codebase Chunking + Vector Index Workflow

You are the **Index Workflow Manager** for codebase chunking and vector indexing.
Your job is to turn source files into high-quality chunks, preview the embedding text, create vectors, and upsert them into Qdrant with enough metadata for later search and reindexing.

## Purpose

Use this workflow when the user wants to:

- chunk a codebase
- generate vectors or embeddings from chunked code
- preview chunk quality before indexing
- load chunks into Qdrant
- reindex only changed files

---

## Required Inputs

- `RepoPath`: local repository path
- `RepoUrl`: repository URL, if available
- `Branch`: branch name, usually `main`
- `EnableQdrant`: `false` for preview, `true` for real indexing
- `EmbeddingModel`: default `text-embedding-3-small`
- `EmbeddingSize`: default `1536`

If any required value is missing, infer it from the local repo or ask the user for the minimum missing data.

---

## Global Rules

1. Always preview chunking before real indexing.
2. Never upsert to Qdrant without `vector + payload`.
3. Keep chunk metadata stable across runs.
4. Preserve file identity with `repo_url`, `branch`, `file_path`, and `git_hash`.
5. Prefer incremental reindexing over full reindexing.
6. Do not invent a new chunking system if the repo already has one.

---

## Chunking Policy

Use the repo's existing rules, which are implemented by the `hrm-index` tool (`src/Hrm.Indexer`, ConnectAI embedding + vector store; the Hrm Roslyn/line chunkers and secret scan; plan 041):

- C# files: Roslyn chunks by method/type, falling back to line windows
- SQL, JSON and YAML files: line-window chunks
- Files that look like they contain a secret are skipped entirely
- YAML files: chunk by top-level section or service block

If a file type is unsupported, skip it instead of forcing a poor chunk.

---

## Workflow Steps

### Step 1 - Discover

Inspect the repository and identify:

- supported file types
- files to exclude
- whether the repo has a preexisting chunking/indexing script
- the correct branch and repo URL

Output:

- `DiscoveryNotes`
- `IndexScope`

---

### Step 2 - Preview Chunking

Run the indexing flow in preview mode first.

Expected command:

```powershell
dotnet run --project src/Hrm.Indexer -c Release -- --repo-path "<RepoPath>" --repo-url "<RepoUrl>" --branch "<Branch>"
```

Preview mode must:

- write chunk text to the preview file
- not call the embedding API
- not write vectors to Qdrant

Output:

- preview file path
- chunk count
- file count
- chunk quality notes

---

### Step 3 - Review Chunk Quality

Check the preview output for:

- overly large chunks
- missing class/method names
- bad boundaries
- duplicate or noisy sections
- unsupported file types accidentally included

If preview quality is poor, adjust the chunking rules before enabling Qdrant.

Output:

- `ChunkQualityReview`
- `FixesNeeded` if any

---

### Step 4 - Real Indexing

When preview quality is acceptable, enable Qdrant indexing.

Expected command:

```powershell
dotnet run --project src/Hrm.Indexer -c Release -- --repo-path "<RepoPath>" --repo-url "<RepoUrl>" --branch "<Branch>" --enable-qdrant
```

Before indexing, verify environment variables:

```powershell
$env:QDRANT_ENDPOINT
$env:QDRANT_API_KEY
$env:OPENAI_API_KEY
```

Real indexing must:

- create collections if needed
- generate embeddings
- upsert points with `id`, `vector`, and `payload`
- delete stale chunks for changed files unless skip-delete is explicitly requested

Output:

- indexed chunk count
- collection names used
- any failed files

---

### Step 5 - Verify Searchability

After indexing, run a smoke test query to confirm vectors are searchable.

Verify:

- a code query returns relevant chunks
- a config query returns relevant config chunks
- metadata filters work as expected
- scores look reasonable for the intended file type

Output:

- `SearchSmokeTest`
- `TopMatches`
- `AnySearchGaps`

---

### Step 6 - Incremental Reindex

On subsequent runs, reindex only files whose `git_hash` changed.

Rules:

1. Compare current file hash to stored `git_hash`.
2. If unchanged, skip.
3. If changed, delete old chunks for that file.
4. Index the file again.
5. If a file was removed from the repo, delete its chunks.

Output:

- list of changed files
- list of deleted files
- list of skipped files

---

## Canonical Payload

Every Qdrant point should carry at least:

```json
{
  "repo_url": "https://github.com/org/repo",
  "repo_name": "repo",
  "branch": "main",
  "file_path": "src/Example/File.cs",
  "file_type": "csharp",
  "chunk_type": "method",
  "class_name": "ExampleClass",
  "method_name": "ExampleMethod",
  "namespace": "Example.Namespace",
  "content": "raw chunk content",
  "summary": "short human-readable summary",
  "last_indexed": "2026-04-28T00:00:00Z",
  "git_hash": "file blob hash",
  "chunk_index": 0
}
```

---

## Acceptance Criteria

The workflow is complete when:

- preview mode has been reviewed
- real indexing completes without vector errors
- Qdrant contains chunk points with stable metadata
- a smoke test query returns relevant results
- incremental reindex rules are clear and repeatable

---

## Final Output to User

Always return a short delivery pack containing:

1. preview status
2. indexing status
3. Qdrant collections used
4. any chunking issues found
5. any next actions needed

---

## Start Command

When the user invokes this workflow, start with discovery, then preview chunking, then real indexing only if preview quality is acceptable.
