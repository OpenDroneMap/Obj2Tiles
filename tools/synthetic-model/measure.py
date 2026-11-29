#!/usr/bin/env python3
"""Runs Obj2Tiles once and reports its time, its memory and the scratch disk it used.

    python3 measure.py <obj2tiles executable> <model.obj> <output folder> [obj2tiles options...]

Linux only (it reads /proc). Prints one line of JSON: the wall time; the peak resident set size the
kernel reports for the process (what /usr/bin/time -v calls the maximum resident set size); the peaks
of its two parts sampled every 50 ms, anonymous memory (which only swap can take away) and pages of
files mapped into the process (which the kernel can drop and read again under memory pressure); the
peak scratch disk under the output folder; the time of each stage, from when its first log line was
printed; and the exit code. A run in a memory limit (systemd-run -p MemoryMax=…, docker run --memory …)
is the test of whether a limit fits: the resident set size counts mapped file pages, which a limit
can reclaim.
"""

import json
import os
import subprocess
import sys
import threading
import time

# The log line that starts each stage, in order; the next one ends it.
STAGE_STARTS = [
    ("decimation", " => Decimation stage"),
    ("splitting", " => Splitting stage"),
    ("root", " ?> Splitting stage done"),
    ("tiling", " => Tiling stage with"),
    ("cleanup", " => Pipeline "),
]


def main():
    if len(sys.argv) < 4:
        sys.exit(__doc__)
    executable, model, output, options = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4:]

    env = dict(os.environ)
    env.setdefault("DOTNET_PROCESSOR_COUNT", "4")
    start = time.monotonic()
    process = subprocess.Popen([executable, *options, model, output], stdout=subprocess.PIPE,
                               stderr=subprocess.STDOUT, text=True, env=env)

    peaks = {"anon_mb": 0, "anon_peak_stage": None, "file_mb": 0, "scratch_mb": 0}
    marks = {}
    done = threading.Event()
    threading.Thread(target=sample_memory, args=(process.pid, peaks, marks, done), daemon=True).start()
    threading.Thread(target=sample_disk, args=(output, peaks, done), daemon=True).start()

    log = []
    for line in process.stdout:
        log.append(line)
        for stage, prefix in STAGE_STARTS:
            if stage not in marks and line.startswith(prefix):
                marks[stage] = time.monotonic() - start

    _, status, usage = os.wait4(process.pid, 0)
    wall = time.monotonic() - start
    done.set()

    stages = {}
    names = [stage for stage, _ in STAGE_STARTS]
    for index, stage in enumerate(names[:-1]):
        following = next((marks[n] for n in names[index + 1:] if n in marks), None)
        if stage in marks and following is not None:
            stages[stage] = round(following - marks[stage], 1)

    exit_code = os.waitstatus_to_exitcode(status)
    print(json.dumps({
        "exit": exit_code,
        "wall_s": round(wall, 1),
        "max_rss_mb": usage.ru_maxrss // 1024,
        **peaks,
        "stages_s": stages,
    }))
    if exit_code != 0:
        sys.stderr.write("".join(log[-30:]))


def sample_memory(pid, peaks, marks, done):
    while not done.is_set():
        try:
            with open(f"/proc/{pid}/status") as status:
                fields = dict(line.split(":", 1) for line in status if ":" in line)
            anon = int(fields.get("RssAnon", "0 kB").split()[0]) // 1024
            mapped = int(fields.get("RssFile", "0 kB").split()[0]) // 1024
            if anon > peaks["anon_mb"]:
                peaks["anon_mb"] = anon
                peaks["anon_peak_stage"] = next(reversed(marks), None)
            peaks["file_mb"] = max(peaks["file_mb"], mapped)
        except (FileNotFoundError, ProcessLookupError, ValueError, RuntimeError):
            pass
        time.sleep(0.05)


def sample_disk(folder, peaks, done):
    while not done.is_set():
        used = 0
        for root, _, files in os.walk(folder):
            for name in files:
                try:
                    used += os.stat(os.path.join(root, name)).st_blocks * 512
                except FileNotFoundError:
                    pass
        peaks["scratch_mb"] = max(peaks["scratch_mb"], used // (1 << 20))
        time.sleep(0.5)


if __name__ == "__main__":
    main()
