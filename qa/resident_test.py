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
            db.executescript("CREATE TABLE history_session(singleton, confirmed, id, writer_pid INTEGER, number INTEGER);"
                             "INSERT INTO history_session VALUES(1,1,'session',77,95);"
                             "CREATE TABLE pending(id);"
                             "CREATE TABLE history_items(kind, created, record);")
            rec = json.loads(db.execute("SELECT record FROM tasks WHERE id=3").fetchone()[0])
            rec.update(created=1000, state="active")
            db.execute("DELETE FROM tasks WHERE id=4")
            db.execute("INSERT INTO history_items VALUES('user_text',1001,?)",
                       (json.dumps({"task_ids": [3], "text": rec["request"]}).encode(),))
            def scoped_stop(expect, **changes):
                db.execute("UPDATE tasks SET record=? WHERE id=3",
                           (json.dumps(dict(rec, **changes), ensure_ascii=False).encode(),))
                db.commit()
                subprocess.run([exe, first["id"], expect], cwd=tmp, check=True, timeout=5,
                               creationflags=subprocess.CREATE_NO_WINDOW)
            scoped_stop("active")
            scoped_stop("rejected", hidden=True)
            scoped_stop("rejected", title="ASK 其他问题 "+tag)
            scoped_stop("rejected", reason="user_takeover")
            scoped_stop("stopped", state="done", reason="paused")
            scoped_stop("rejected", state="done", reason="user_takeover")
            db.execute("INSERT INTO pending VALUES(1)")
            scoped_stop("rejected")
            db.execute("DELETE FROM pending")
            publish(db, 4, "replacement", "replacement")
            scoped_stop("rejected")
            second_process = subprocess.check_output([exe, first["id"]], cwd=tmp, timeout=10,
                                                     creationflags=subprocess.CREATE_NO_WINDOW)
            print("PASS scoped question stop requires current writer, session, task, queue and terminal evidence")
            for f in (tmp / "jobs").glob("*.bin"):
                assert b"Fixture" not in f.read_bytes() and "选哪个？".encode() not in f.read_bytes()
            print(f'{count + int(second_process)} checks passed, question wake + persistence {second["question_ms"]} ms')
        finally:
            db.close()

if __name__ == "__main__":
    run()
