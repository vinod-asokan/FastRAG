# FastRAG test results, version 3, with a GPU

31 December 2026. 56 questions over the five sample PDFs (50 pages, three of them scanned), on Windows with 16 processor threads, 15 GB of RAM and an NVIDIA GeForce RTX 4060 Laptop GPU with 8 GB of memory. Both models ran fully on the GPU.

"Passed" means that the answer was correct and every reference was to a page that states it. For questions without an answer in the PDFs, it means that the app gave none.

| Model | GPU | Passed | Answer correct | References correct | Wrong or incomplete answer shown | Claims removed | Typical time | Longest time |
|---|---|---|---|---|---|---|---|---|
| Low (qwen3.5:2b) | on | 49 of 56 | 49 | 51 | 5 | 8 | 2.6 s | 14.2 s |
| Normal (qwen3.5:4b) | on | 50 of 56 | 50 | 52 | 4 | 5 | 3.7 s | 19.7 s |

| Kind of question | Low | Normal |
|---|---|---|
| fact | 20 of 22 | 20 of 22 |
| two PDFs | 2 of 2 | 1 of 2 |
| follow-up | 3 of 3 | 2 of 3 |
| no answer | 6 of 7 | 7 of 7 |
| trick | 2 of 2 | 2 of 2 |
| scan | 5 of 5 | 5 of 5 |
| table | 5 of 5 | 5 of 5 |
| picture | 2 of 2 | 2 of 2 |
| two facts | 2 of 3 | 3 of 3 |
| two steps | 2 of 5 | 3 of 5 |

After this run, one small change was made: a sentence that a model repeats word for word is now shown only once.
