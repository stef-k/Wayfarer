"""Measure isolation of the dedicated, transient ARM64 service during a render."""
from pathlib import Path
import os
import pwd
import subprocess
import sys
import socket
import grp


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


def observe(launcher, browser, renderers):
    """Correlate the single browser and its renderers to the service by ancestry."""
    uid = pwd.getpwnam("wayfarer").pw_uid
    live = {}
    for proc in Path("/proc").glob("[0-9]*"):
        try:
            if proc.stat().st_uid == uid:
                live[proc.name] = snapshot(proc)

        except (FileNotFoundError, ProcessLookupError):
            continue
    assert launcher.isdecimal() and live[launcher]["path"].endswith("/dotnet")
    assert b"Wayfarer.dll" in (Path("/proc") / launcher / "cmdline").read_bytes()
    print(launcher, live[launcher], flush=True)
    browsers = {pid: row for pid, row in live.items() if row["path"].endswith("/chrome-headless-shell")}
    # Select roles using the active browser session, then independently verify lineage.
    base = browsers[browser]
    assert base["path"] == sys.argv[2]
    assert {"--disable-gpu", "--disable-dev-shm-usage", "--headless"} <= set(base["flags"])
    driver = live[base["PPid"]]
    print(base["PPid"], driver, browser, base, flush=True)
    assert driver["path"].endswith("/node") and driver["PPid"] == launcher
    assert base["profile"].split()[0] == "wayfarer-681-shell-1248"
    assert "--no-sandbox" not in base["flags"]
    assert renderers and browser not in renderers
    for pid in renderers:
        row = browsers[pid]
        print(pid, row, flush=True)
        assert row["path"] == base["path"]
        while pid != browser:
            pid = live[pid]["PPid"]
            print("ancestor", pid, flush=True)
        assert "--no-sandbox" not in row["flags"]
        assert row["Seccomp"] == "2" and row["NoNewPrivs"] == "1"
        assert int(row["CapEff"], 16) == 0
        for parent in (base, live[launcher]):
            assert int(row["Seccomp_filters"]) > int(parent["Seccomp_filters"])
            assert all(row[ns] != parent[ns] for ns in ("pid", "user", "net"))
    print("Verified renderer isolation", renderers, flush=True)


# The test owns its child application. The systemd cgroup bounds both and all browser descendants.
command = [
    "systemd-run", "--pipe", "--wait", "--collect", "--unit=wayfarer681",
    "--uid=wayfarer", "--working-directory=/home/wayfarer",
    "--setenv=PATH=" + str(Path(sys.argv[1]).parent) + ":/usr/bin:/bin",
    "--setenv=PLAYWRIGHT_BROWSERS_PATH=/wayfarer-681/wayfarer-browsers",
    "--setenv=WAYFARER_TEST_PUBLISH_DIRECTORY=/wayfarer-681/probe",
    "--setenv=WAYFARER_TEST_ARTIFACT_DIRECTORY=/home/wayfarer/output",
    "--setenv=WAYFARER_TEST_POSTGRES_CONNECTION=Host=127.0.0.1;Port=55432;Database=wayfarer_import_tests;Username=wayfarer_ci",
    "--setenv=TMPDIR=/home/wayfarer/tmp", sys.argv[1], "vstest",
    "/wayfarer-681/tests/Wayfarer.Tests.dll", "--Tests:PublishedReadOnlyRuntimeTests",
    "--Logger:trx;LogFileName=published.trx", "--ResultsDirectory:/home/wayfarer/output"]
with socket.socket(socket.AF_UNIX) as server:
    server.bind("/wayfarer-681/inspect")
    os.chown("/wayfarer-681/inspect", 0, grp.getgrnam("wayfarer").gr_gid)
    os.chmod("/wayfarer-681/inspect", 0o660)
    server.listen()
    server.settimeout(1)
    events = []
    with subprocess.Popen(command) as process:
        while process.poll() is None:
            try:
                client, _ = server.accept()
            except TimeoutError:
                continue
            with client:
                client.settimeout(5)
                line = client.makefile("r").readline(1024)
                operation, launcher, browser, *renderers = line.split()
                print("CDP", operation, launcher, browser, renderers, flush=True)
                observe(launcher, browser, renderers)
                events.append((operation, browser))
                client.sendall(b"ok\n")
        if process.returncode:
            sys.exit(process.returncode)
    assert [op for op, _ in events] == ["thumbnail", "map", "map", "pdf"]
    assert events[0][1] != events[1][1] and len({pid for _, pid in events[1:]}) == 1
