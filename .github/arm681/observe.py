"""Read only live process metadata for the dedicated ephemeral service UID."""
from pathlib import Path
import os
import pwd
import subprocess
import sys


def observe():
    """Record launcher, driver, browser and renderer restrictions while the page is live."""
    uid = pwd.getpwnam("wayfarer").pw_uid
    for proc in Path("/proc").glob("[0-9]*"):
        try:
            if proc.stat().st_uid != uid:
                continue
            args = (proc / "cmdline").read_bytes().replace(b"\0", b" ").decode()
            status = (proc / "status").read_text().splitlines()
            fields = [line for line in status if line.startswith(
                ("PPid:", "Uid:", "Gid:", "NSpid:", "Cap", "NoNewPrivs:", "Seccomp"))]
            namespaces = {key: os.readlink(proc / "ns" / key) for key in ("user", "pid", "net", "mnt")}
            print(proc.name, (proc / "exe").readlink(), args, fields, namespaces,
                  (proc / "attr/current").read_text().strip(), flush=True)
        except (FileNotFoundError, ProcessLookupError):
            continue


def run(mode):
    """Match the native unit's identity and external bundle with an isolated home."""
    command = [
        "systemd-run", "--pipe", "--wait", "--collect", "--uid=wayfarer",
        "--working-directory=/opt/probe", "--setenv=PLAYWRIGHT_BROWSERS_PATH=/opt/wayfarer-browsers",
        "--setenv=TMPDIR=/home/wayfarer/tmp", sys.argv[1], "/opt/probe/Probe.dll", mode]
    with subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True) as process:
        for line in process.stdout:
            print(line, end="", flush=True)
            if line.startswith("rendered "):
                observe()
                process.stdin.write("observed\n")
                process.stdin.flush()
        return process.wait()


# Never mask the primary failure with a successful control.
result = run("sandbox")
if result == 42:
    print("current-policy control status", run("control"))
sys.exit(result)
