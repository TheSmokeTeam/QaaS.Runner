"""Run from any directory with temporal 1.10.1, moto_server and .NET 10 installed.

Set TEMPORAL_CLI or MOTO_SERVER to use an executable outside PATH.
Set RUNNER_E2E_DLL to exercise an already built candidate.
"""
import os
import re
import socket
import subprocess
import tempfile
import time
from contextlib import ExitStack
from pathlib import Path


def start(stack, command, port, output, env=None):
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", port))
    process = subprocess.Popen(command, stdout=output, stderr=subprocess.STDOUT, env=env)

    def stop():
        if process.poll() is None:
            if os.name == "nt":
                # Console-script launchers may have spawned a Python child that owns the socket.
                subprocess.run(["taskkill", "/pid", str(process.pid), "/t", "/f"],
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=False)
            else:
                process.terminate()
            try:
                process.wait(timeout=10)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()

    stack.callback(stop)
    deadline = time.monotonic() + 45
    while time.monotonic() < deadline and process.poll() is None:
        try:
            with socket.create_connection(("127.0.0.1", port), timeout=1):
                return
        except OSError:
            time.sleep(0.1)
    output.seek(0)
    raise RuntimeError(f"{command[0]} failed to listen on {port}: {output.read()[-2000:]}")


def main():
    project = Path(__file__).resolve().parents[2]
    candidate = os.environ.get("RUNNER_E2E_DLL")
    if not candidate:
        subprocess.run(["dotnet", "build", project, "-c", "Release"], check=True)
        candidate = project / "bin/Release/net10.0/QaaS.Runner.E2ETests.dll"
    with tempfile.TemporaryDirectory() as state, ExitStack() as stack:
        temporal_log = stack.enter_context(open(Path(state) / "temporal.log", "w+b"))
        s3_log = stack.enter_context(open(Path(state) / "s3.log", "w+b"))
        start(stack, [os.environ.get("TEMPORAL_CLI", "temporal"), "server", "start-dev",
                      "--ip", "127.0.0.1", "--port", "18628", "--headless",
                      "--dynamic-config-value", "activity.enableStandalone=true"], 18628, temporal_log)
        start(stack, [os.environ.get("MOTO_SERVER", "moto_server"), "-H", "127.0.0.1",
                      "-p", "18629"], 18629, s3_log)
        restricted_log = stack.enter_context(open(Path(state) / "restricted-s3.log", "w+b"))
        start(stack, [os.environ.get("MOTO_SERVER", "moto_server"), "-H", "127.0.0.1",
                      "-p", "18630"], 18630, restricted_log, dict(os.environ, INITIAL_NO_AUTH_ACTION_COUNT="0"))
        subprocess.run(["dotnet", Path(candidate).resolve(), "temporal-acceptance"],
                       cwd=state, check=True, timeout=150)
        s3_log.seek(0)
        visits = {}
        for method, key in re.findall(rb'"(GET|PUT) /qaas-acceptance/([^ ?]+)(?:\?[^ ]*)? HTTP/1\.[01]" 200',
                                     s3_log.read()):
            visits.setdefault(key, set()).add(method)
        # Two iterations produce one large argument and one distinct large result each.
        if len(visits) < 2 or len(visits) > 4 or any(v != {b"GET", b"PUT"} for v in visits.values()):
            raise AssertionError(f"Expected 2–4 distinct offloaded keys, each written and read. Observed {visits!r}")
        print(f"Confirmed successful PUT and GET on all {len(visits)} distinct large payload keys.")


if __name__ == "__main__":
    main()
