# Synthetic model and measurement

Two scripts for measuring how Obj2Tiles' time and memory grow with the size of a model: `generate.py` writes a textured model of a chosen number of triangles and texture pages, and `measure.py` runs Obj2Tiles over it and reports its time, its memory and the scratch disk it used. Python 3 standard library only; `measure.py` reads `/proc`, so Linux only.

## The model

A z-up heightfield: a square grid of quads one metre apart, two triangles each, with rolling hills for heights. Its texture coordinates are laid out as a photogrammetry texturer lays them out: the grid is cut into square patches of 32 by 32 quads, each mapped to a cell of one texture page, the patches shuffled so that every part of the model uses every page. Each split tile therefore reads from every page, which is the worst case for memory. The pages are 8-bit RGB PNG files of a flat pattern, about 1.5 MB each at 8192²; the memory a decoded page takes does not depend on how well it compresses.

```sh
python3 generate.py m1-p16 --triangles 1010000 --pages 16    # 711² quads, 16 pages of 8192²
```

`--page-size` changes the size of a page, `--patch` the quads along the side of a patch, `--seed` the shuffle.

## A measurement

```sh
python3 measure.py ./Obj2Tiles m1-p16/model.obj out --local
```

Everything after the output folder is passed to Obj2Tiles. `DOTNET_PROCESSOR_COUNT` is 4 unless set. It prints one line of JSON:

| Field | Meaning |
|---|---|
| `exit` | Obj2Tiles' exit code (the last 30 lines of its log follow on stderr when it is not 0) |
| `wall_s` | wall time |
| `max_rss_mb` | peak resident set size, as `/usr/bin/time -v` reports it |
| `anon_mb`, `anon_peak_stage` | peak anonymous memory, sampled every 50 ms, and the stage it was reached in: memory only swap can take away |
| `file_mb` | peak of the pages of files mapped into the process, sampled likewise: the decoded textures, which the kernel can drop and read again |
| `scratch_mb` | peak disk used under the output folder (intermediate files, decoded textures and the tileset), sampled every 0.5 s |
| `stages_s` | time of each stage, from the log line that starts it to the one that starts the next: `decimation`, `splitting`, `root` (the root tile) and `tiling` |

The resident set size counts mapped file pages, which a memory limit reclaims rather than killing the process, so whether a run fits a limit is found by running it in one:

```sh
sudo systemd-run --scope -p MemoryMax=2G -p MemorySwapMax=0 python3 measure.py ./Obj2Tiles m1-p16/model.obj out --local
docker run --memory 2g --memory-swap 2g ...
```
