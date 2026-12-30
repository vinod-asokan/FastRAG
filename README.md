# FastRAG

Ask questions about your PDFs and get answers with the file and page they came from. Everything runs on your own computer.

It is a proof of concept in C# and .NET 10 for retrieval-augmented generation (RAG) with small local models. The [technical design](docs/technical-design.pdf) explains how it works and [PLAN.md](PLAN.md) records the decisions. The latest [test results](docs/test-results-version-3.md) show what it gets right and wrong.

![FastRAG comparing the lengths of two boats, with page references and the agents' steps](docs/design-source/diagrams/app.png)

## Run it

You need Windows, an internet connection for the first run, and about 8 GB of memory for the Low model or 16 GB for Normal. A graphics card helps but isn't required.

Download or clone this repository, then double-click `start.bat`. It checks for the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), the Microsoft Visual C++ runtime and [Ollama](https://ollama.com/download), offers to install whichever is missing, starts Ollama and opens FastRAG in your browser.

Choose Low or Normal and wait for the model and the Qdrant search database to download. Then add PDFs, or a whole folder of them, and ask a question. Up to 500 pages can be searched together. The `samples` folder has five documents to try: four made-up ones, one of them a scan, and the NIST Cybersecurity Framework 2.0, a public-domain US government publication.

Scanned pages, tables and text in pictures are read too. A scanned page takes a second or two to add.

The **Use GPU** switch at the top decides whether the models may use the graphics card. Turn it off to keep the card free for something else.

Your PDFs, their search data and Qdrant are kept in `%LOCALAPPDATA%\FastRAG`.

## What the first run downloads

The repository contains no models or supporting programs. They come from their publishers:

| Part | Size | How it is installed |
|---|---|---|
| .NET 10 SDK, Visual C++ runtime and Ollama | varies | `start.bat` asks first, then uses `winget` |
| C# libraries and the text recognition models | varies | From NuGet, when `start.bat` builds the app |
| Low or Normal model (Qwen3.5 2B or 4B) | about 2.7 or 3.3 GB | The app, through Ollama, when you choose one |
| Search model (nomic-embed-text) | 274 MB | The app, together with the first model |
| Qdrant 1.20.4 | about 33 MB | The app, which checks the file before using it |

After that, FastRAG answers questions without an internet connection.

## How it answers

Four agents handle each question, and the sidebar shows what each one did:

1. **Sentry** cleans up the question, completes follow-ups and blocks attempts to change the app's instructions.
2. **Scout** lists the facts the question needs and searches the ticked PDFs for each one, by words and by meaning. It then has to quote the evidence for each part of the question. If something is missing, it decides to search again in other words or to open a whole page.
3. **Scribe** writes an answer from the passages Scout found, with a reference for each claim. If no page states the answer, it states the facts and draws a conclusion from them.
4. **Arbiter** checks each claim against its page and removes any it can't confirm. It checks a conclusion against the facts that passed, and the app shows it separately as **Worked out from these pages**.

A chat holds up to 4 questions. **New chat** clears it and starts again.

## Start it from a terminal

To start it yourself, open Ollama, run `dotnet run --project src/FastRag` and go to <http://localhost:5246>.

## Test it

`dotnet test` checks the code. It uses stand-ins for the language model and Qdrant, so it needs neither. To include the test of the real Qdrant, set `FASTRAG_TEST_QDRANT` to the path of its program.

`test.bat` checks the answers with the real models. It asks 56 questions with known answers and pages, on Low and Normal, with the GPU on and off, and saves a report in the `results` folder. Expect it to take an hour or more. For a shorter run, name what to test, as in `test.bat low gpu`.

To test your own PDFs, put them in a folder with a `questions.json` in the same form as `tests/FastRag.Evaluation/questions.json`, and give its path, as in `test.bat "D:\My PDFs" low gpu`.

## Licence

FastRAG is available under the [MIT licence](LICENSE). The software and models it downloads have their own licences, listed in [PLAN.md](PLAN.md#tools). `samples/nist-csf-2.0.pdf` is a publication of the US National Institute of Standards and Technology and isn't covered by FastRAG's licence. NIST doesn't endorse this project.
