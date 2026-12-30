# FastRAG plan

Status: agreed on 29 December 2026. All steps, including versions 2 and 3, are built. The accuracy test has run without a GPU ([version 1](docs/test-results-without-gpu.md), [version 2](docs/test-results-version-2.md)) and with one ([version 3](docs/test-results-version-3.md)).
Last updated: 30 December 2026

## Goal

A lightweight, fully open-source C# app that answers questions about uploaded PDFs and gives the file and page number behind each answer. It is a proof of concept for a portfolio, to show practical RAG (retrieval-augmented generation) skills.

## Decisions

| # | Question | Decision |
|---|---|---|
| 1 | Computers | Windows only for now. The tools also support macOS and Linux, but we won't claim support without testing. |
| 2 | Agents | Plain C#, with no agent framework. |
| 3 | Number of PDFs | One or more can be searched together, up to 500 pages combined. |
| 4 | Keeping PDFs | Kept on the user's computer until the user deletes them. |
| 5 | Follow-up questions | Supported within a chat of 4 questions in total. The app states the limit from the start, shows how many are left, and asks the user to open a new chat after the fourth. A new chat remembers nothing from the old one. |
| 6 | When answers appear | Only after they have been checked. |
| 7 | Page limit | 500 pages (200 in the first version) across the PDFs selected for search. Saved PDFs that aren't selected don't count. |
| 8 | Test PDFs | Made-up or public-domain ones, so they can go in the public repository. |
| 9 | Publishing | GitHub repository with an MIT licence. It holds only the source, documents and sample PDFs. Models and supporting software are downloaded during setup. |
| 10 | Vector database | Qdrant, for learning and the portfolio. At this size it is not more accurate than the earlier search in SQLite. |
| 11 | Agentic search | Scout, not the code, judges what was found and decides whether to search again or open a page, up to 3 rounds. |

## Requirements

- C# project, developed in VS Code.
- Runs locally, for one user at a time.
- English PDFs, including scanned pages, tables, and text in pictures. What a photo or chart shows without words is not described.
- As lightweight as possible, with every component open source.
- No model ships with the app. The user chooses Low or Normal to suit their computer.
- A GPU helps but is not required, and a switch in the app turns its use on or off.

## Model options

| Option | Model | Download | Meant for |
|---|---|---|---|
| Low | Qwen3.5 2B | about 2.7 GB | 8 GB RAM, no GPU |
| Normal | Qwen3.5 4B | about 3.3 GB | 16 GB RAM, or a GPU |

Both also need the 274 MB search model. The "meant for" column is an estimate until it is tested on such computers. If 2B is too slow on low-spec computers, Low can use the 0.8B version (about 1.2 GB).

## Tools

| Part | Tool | Licence |
|---|---|---|
| App and web page | .NET 10, ASP.NET Core with Blazor | MIT |
| PDF reading | PdfPig, with Tabula for tables that have drawn lines | Apache 2.0, MIT |
| Reading scans and pictures | RapidOcrNet with PP-OCRv5 models, and PDFtoImage to draw the page | Apache 2.0, MIT |
| Running models | Ollama, installed separately by the user | MIT |
| Connecting to Ollama | OllamaSharp | MIT |
| LLM | Qwen3.5 2B or 4B | Apache 2.0 |
| Search model | nomic-embed-text | Apache 2.0 |
| Vector database | Qdrant, downloaded by the app and run in the background | Apache 2.0 |
| Text, settings and word search | SQLite file | Public domain (C# library: MIT) |

## How it works

**Adding a PDF**
1. PdfPig reads the text one page at a time. Scanned pages and pictures go through text recognition. Table rows are written with their column names, such as "Boat: Thomas Quill | Length: 37 feet".
2. The text is split into short passages. No passage crosses a page, so its page number is always exact. Headers and footers repeated on every page are removed.
3. The search model turns each passage into numbers that represent its meaning, and Qdrant stores them. SQLite stores the passage with its file name and page number.
4. The user selects which saved PDFs to search. The app blocks a selection of more than 500 pages combined and says why.

**Asking a question**
1. **Sentry, the question agent:** fixed rules check length and block known prompt-injection patterns with a reason, then the LLM tidies the wording. For a follow-up, it uses the previous question and answer to rewrite it as a complete question, so "what about the second one?" can be searched properly.
2. **Scout, the search agent:** the LLM lists the facts that the question needs, and Scout searches the selected PDFs for each one, by meaning and by keyword. This helps when the facts are in different PDFs. The LLM then quotes the words that answer each part of the question. For a part it can't quote, it decides to search in other words or to open a whole page, and judges again. It stops when it has everything, finds nothing new or reaches 3 rounds.
3. **Scribe, the writing agent:** the LLM answers using only those passages and cites a file and page for each claim. If a question compares things or is about the user's own case, Scribe states the facts and then a conclusion that starts with "So". Earlier answers are never used as evidence, so a mistake in one can't be cited in the next.
4. **Arbiter, the answer agent:** code confirms that every claim cites a passage that was found and that its numbers appear there, then the LLM checks that the passage supports the claim. If a claim fails because Scribe named the wrong passage, the closest passage is checked too. A conclusion is checked against the facts that passed, and any sum is checked in code. Claims that fail are removed.
5. **Result:** the user sees the answer, file and page references, and source text. Conclusions appear separately under "Worked out from these pages". A sidebar shows what each agent did. If no claim is confirmed, the app says "not found".

PDF text is always treated as content, never as instructions, because a PDF can contain prompt injection too.

## Steps

1. **Answer with page references.** Ollama check, Low or Normal choice, model download with progress, upload and selection of one or more PDFs with a page limit, search and cited answers on a basic web page.
   *Done when:* with two test PDFs selected, a question gets a correct answer with the correct file and page.
2. **Add the two agents.** The question agent, follow-up questions with the 4-question chat limit, and the answer agent described above.
   *Done when:* follow-up questions find the right pages, the chat stops at 4 questions with a clear message, injection attempts are rejected, and unanswerable questions return "not found" in our test cases.
3. **Test it.** 35 questions with known answers and pages, including follow-ups, questions that need two PDFs, and some with no answer. Compare Low and Normal, with and without the GPU.
   *Done when:* accuracy, citation correctness and response times are recorded.
4. **Make it portfolio-ready.** Setup script, README, architecture diagram, screenshots and test results.
   *Done when:* someone can clone the repository and run the app by following the README.

5. **Version 2** (built before step 4). Qdrant, agentic search, text recognition, table reading, 500 pages and adding a folder. The accuracy test grew to 56 questions over five PDFs.
6. **Version 3.** Answers worked out from cited facts, a search for each part of a question, and correct reading of tables in PDFs printed from a web browser. `test.bat` can also test the user's own PDFs.

## Risks

- **Small models make mistakes.** The answer agent uses the same small LLM, so it will miss some errors. The page check in code does not depend on the LLM, and the test results show how well the rest works.
- **Prompt-injection screening is not complete protection.** It reduces the risk but cannot catch everything.
- **Several LLM calls per question.** On a laptop with an RTX 4060, a simple question typically takes about 3 seconds on Low and 4 on Normal. Without a GPU, version 2 took about 19 and 48 seconds. Adding 500 pages took just under 5 minutes.
- **Searching again has helped little so far.** In the test it ran mostly for questions without an answer. For one two-step question it found a page that the first search had missed, but the answer was still incomplete.
- **Worked-out answers can be wrong.** The small models make mistakes when they apply a rule or read a long table, and Arbiter doesn't catch all of them. Normal is clearly better at this than Low.
- **Follow-ups can be misread.** A small model may rewrite a follow-up wrongly, so the app shows the question it actually searched for.
- **Tables and multi-column pages** can still come out of a PDF in the wrong order, although most tables are now recognised.
- **Text recognition makes mistakes,** for example a missing letter or space on a poor scan. Handwriting is not supported.
- **Scout can be satisfied too early.** A small model sometimes accepts a quote that doesn't answer the question. Scribe and Arbiter still check it.
- **True claims are sometimes removed.** A small model may name the wrong passage as its source, and then Arbiter can't confirm the claim.

## Out of scope for now

Handwriting, descriptions of photos and charts, Word files, other languages, multiple users, cloud hosting and user accounts.
