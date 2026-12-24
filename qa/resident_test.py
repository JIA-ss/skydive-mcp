"""Validate asynchronous Windows receipts against a disposable SQLite WAL fixture."""
import json
import pathlib
import sqlite3
import subprocess
import tempfile
import threading
import uuid

exe = pathlib.Path(__file__).resolve().parents[1] / "dist" / "ResidentFixture.exe"

def publish(db, i, request, title):
    row = dict(id=i, request=request, title=title, submission_id=str(uuid.uuid4()),
               source="typed", state="done")
    db.execute("INSERT INTO tasks(id,record) VALUES(?,?)",
               (i, json.dumps(row, ensure_ascii=False).encode()))
    db.commit()

def run():
    with tempfile.TemporaryDirectory(prefix="SkydiveFixture-") as temp:
        tmp = pathlib.Path(temp)
        db = sqlite3.connect(tmp / "primary.sqlite3")
        try:
            db.executescript("PRAGMA journal_mode=WAL;PRAGMA user_version=4;"
                             "CREATE TABLE tasks(id INTEGER PRIMARY KEY,record BLOB);")
            publish(db, 1, "irrelevant", "NO unrelated")
            with subprocess.Popen([exe], cwd=tmp, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                  text=True, encoding="utf-8", creationflags=subprocess.CREATE_NO_WINDOW) as p:
                watchdog = threading.Timer(20, p.kill)
                watchdog.start()
                try:
                    first = json.loads(p.stdout.readline())
                    tag = first["tag"]
                    publish(db, 2, "different "+tag, "ASK wrong "+tag)
                    publish(db, 3, first["prompt"], "ASK 选哪个？ "+tag)
                    print("ready", file=p.stdin, flush=True)
                    second = json.loads(p.stdout.readline())
                    publish(db, 4, second["prompt"], "OK done "+second["tag"])
                    print("ready", file=p.stdin, flush=True)
                    count = int(p.stdout.readline())
                    assert p.wait(timeout=10) == 0
                finally:
                    watchdog.cancel()
                    if p.poll() is None:
                        p.kill()
            second_process = subprocess.check_output([exe, first["id"]], cwd=tmp, timeout=10,
                                                     creationflags=subprocess.CREATE_NO_WINDOW)
            for f in (tmp / "jobs").glob("*.bin"):
                assert b"Fixture" not in f.read_bytes() and "选哪个？".encode() not in f.read_bytes()
            print(f'{count + int(second_process)} checks passed, question wake + persistence {second["question_ms"]} ms')
        finally:
            db.close()

if __name__ == "__main__":
    run()
