"""Measure isolation of the dedicated, transient ARM64 service during a render."""
from pathlib import Path
import os
import pwd
import subprocess
import sys


def snapshot(proc):
    """Keep isolation fields and allowlisted switches only."""
    fields = ("PPid", "Uid", "NSpid", "CapEff", "NoNewPrivs", "Seccomp", "Seccomp_filters")
    status = dict(line.split(":", 1) for line in (proc / "status").read_text().splitlines())
    info = {key: status[key].strip() for key in fields}
    info.update({key: os.readlink(proc / "ns" / key) for key in ("user", "pid", "net", "mnt")})
    info["profile"] = (proc / "attr/current").read_text().strip()
    info["path"] = str((proc / "exe").readlink())
    args = (proc / "cmdline").read_bytes().decode().split("\0")
    allowed = {"--disable-dev-shm-usage", "--disable-gpu", "--headless", "--no-sandbox"}
    info["flags"] = [arg for arg in args if arg in allowed]
    return info


def observe(browser, renderers):
    """Correlate the single browser and its renderers to the service by ancestry."""
    uid = pwd.getpwnam("wayfarer").pw_uid
    live = {}
    for proc in Path("/proc").glob("[0-9]*"):
        try:
            if proc.stat().st_uid == uid:
                live[proc.name] = snapshot(proc)
                print(proc.name, live[proc.name], flush=True)
        except (FileNotFoundError, ProcessLookupError):
            continue
    launcher, = [pid for pid, row in live.items() if row["path"].endswith("/dotnet")]
    browsers = {pid: row for pid, row in live.items() if row["path"].endswith("/chrome-headless-shell")}
    # Select roles using the active browser session, then independently verify lineage.
    base = browsers[browser]
    driver = live[base["PPid"]]
    assert driver["path"].endswith("/node") and driver["PPid"] == launcher
    assert base["profile"].split()[0] == "wayfarer-681-shell-1248"
    assert "--no-sandbox" not in base["flags"]
    assert renderers and browser not in renderers
    for pid in renderers:
        row = browsers[pid]
        assert row["path"] == base["path"]
        while pid != browser:
            pid = live[pid]["PPid"]
        assert "--no-sandbox" not in row["flags"]
        assert row["Seccomp"] == "2" and row["NoNewPrivs"] == "1"
        assert int(row["CapEff"], 16) == 0
        for parent in (base, live[launcher]):
            assert int(row["Seccomp_filters"]) > int(parent["Seccomp_filters"])
            assert all(row[ns] != parent[ns] for ns in ("pid", "user", "net"))
    print("Verified renderer isolation", renderers, flush=True)


# Hold the page open until process inspection completes. No control launch.
command = [
    "systemd-run", "--pipe", "--wait", "--collect", "--unit=wayfarer681",
    "--uid=wayfarer", "--working-directory=/wayfarer-681/probe",
    "--setenv=PLAYWRIGHT_BROWSERS_PATH=/wayfarer-681/wayfarer-browsers",
    "--setenv=TMPDIR=/home/wayfarer/tmp", sys.argv[1], "/wayfarer-681/probe/Probe.dll", "sandbox"]
with subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True) as process:
    observed = False
    roles = {"browser": [], "renderer": []}
    for line in process.stdout:
        print(line, end="", flush=True)
        if line.startswith("cdp "):
            _, role, pid = line.split()
            roles[role].append(pid)
        if line.strip() == "inspect":
            browser_pid, = roles["browser"]
            observe(browser_pid, roles["renderer"])
            observed = True
            process.stdin.write("observed\n")
            process.stdin.flush()
    sys.exit(process.wait() or (0 if observed else 1))
