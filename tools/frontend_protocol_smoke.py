"""Offline smoke tests for the optional NDJSON frontend protocol."""
import json
import queue
import subprocess
import sys
import tempfile
import threading


class Session:
    def __init__(self, command, args):
        self.stderr = tempfile.TemporaryFile(mode="w+t", encoding="utf-8")
        self.process = subprocess.Popen(
            [*command, "-json", *args], stdin=subprocess.PIPE,
            stdout=subprocess.PIPE, stderr=self.stderr,
            text=True, encoding="utf-8",
        )
        self.events = queue.Queue()
        self.seq = 0
        self.reader = threading.Thread(target=self.read, daemon=True)
        self.reader.start()
        assert self.next()["type"] == "hello"

    def read(self):
        for line in self.process.stdout:
            self.events.put(line)
        self.events.put(None)

    def next(self):
        line = self.events.get(timeout=20)
        assert line is not None, "stdout ended before expected event"
        event = json.loads(line)
        assert event["v"] == 1
        assert event["seq"] == self.seq + 1
        self.seq = event["seq"]
        return event

    def send(self, command):
        self.process.stdin.write(json.dumps(command) + "\n")
        self.process.stdin.flush()

    def until(self, kind):
        while True:
            event = self.next()
            if event["type"] == kind:
                return event
            assert event["type"] != "result", f"unexpected result: {event}"

    def finish(self, code):
        result = self.until("result")
        assert result["exitCode"] == code, result
        assert self.process.wait(timeout=20) == code
        assert self.events.get(timeout=5) is None, "output after result"
        return result

    def close(self):
        if self.process.poll() is None:
            self.process.kill()
            self.process.wait()
        self.process.stdin.close()
        self.process.stdout.close()
        self.stderr.close()


def main():
    if len(sys.argv) < 2:
        raise SystemExit("usage: frontend_protocol_smoke.py <CLI command> [CLI args]")
    command = sys.argv[1:]
    for args in (["-app", "0"], ["-app", "372000", "-password", "dummy-not-a-secret"]):
        session = Session(command, args)
        try:
            assert session.finish(1)["status"] == "failed"
        finally:
            session.close()
    session = Session(command, ["-app", "372000", "-username", "protocol-smoke-test"])
    try:
        prompt = session.until("prompt")
        assert prompt["kind"] == "password"
        session.send({"type": "response", "requestId": prompt["requestId"] + 1, "value": "dummy"})
        session.until("protocol_error")
        session.send({"type": "cancel"})
        assert session.finish(130)["status"] == "cancelled"
    finally:
        session.close()
    print("Frontend protocol smoke: PASS")


if __name__ == "__main__":
    main()
