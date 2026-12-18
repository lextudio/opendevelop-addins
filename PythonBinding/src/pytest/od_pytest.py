"""OpenDevelop's pytest plugin: reports collection and results as JSON lines to the file in OD_PYTEST_REPORT.

The Unit Tests pad loads it with ``-p od_pytest``. Each line is one JSON object with an ``event``:

* ``item``: a collected test (``nodeid``, ``name``, ``originalname``, ``cls``, ``file``, ``line``, 1-based);
* ``collecterror``: a file that could not be collected (``nodeid``, ``message``);
* ``started`` and ``result``: a test began or ended (``outcome`` passed, failed, skipped or errored; ``duration`` in
  seconds; ``message``, ``longrepr``, ``file``, ``line``);
* ``finished``: the session ended (``exitstatus``).

It writes to a file of its own because pytest captures the standard streams while tests run.
"""

import json
import os

_report = None


def _write(record):
    if _report is not None:
        _report.write(json.dumps(record) + "\n")
        _report.flush()


def pytest_configure(config):
    global _report
    path = os.environ.get("OD_PYTEST_REPORT")
    if path and _report is None:
        _report = open(path, "a", encoding="utf-8")


def pytest_collection_finish(session):
    for item in session.items:
        path, line, _ = item.location
        cls = getattr(item, "cls", None)
        _write({
            "event": "item",
            "nodeid": item.nodeid,
            "name": item.name,
            "originalname": getattr(item, "originalname", item.name),
            "cls": cls.__name__ if cls is not None else None,
            "file": str(item.path) if hasattr(item, "path") else os.path.abspath(path),
            "line": (line or 0) + 1,
        })


def pytest_collectreport(report):
    if report.failed:
        _write({"event": "collecterror", "nodeid": report.nodeid, "message": str(report.longrepr)})


def pytest_runtest_logstart(nodeid, location):
    _write({"event": "started", "nodeid": nodeid})


def pytest_runtest_logreport(report):
    # One result per test: the call's, or the setup's when the test did not get that far; a failing teardown adds an error.
    if report.when == "call" or (report.when == "setup" and not report.passed) or (report.when == "teardown" and report.failed):
        record = {"event": "result", "nodeid": report.nodeid, "duration": report.duration}
        if report.passed:
            record["outcome"] = "passed"
        elif report.skipped:
            record["outcome"] = "skipped"
            if isinstance(report.longrepr, tuple) and len(report.longrepr) == 3:
                reason = str(report.longrepr[2])
                record["message"] = reason[len("Skipped: "):] if reason.startswith("Skipped: ") else reason
        else:
            record["outcome"] = "failed" if report.when == "call" else "errored"
            record["longrepr"] = str(report.longrepr)
            crash = getattr(report.longrepr, "reprcrash", None)
            if crash is not None:
                record["message"] = crash.message
                record["file"] = os.path.abspath(str(crash.path))
                record["line"] = crash.lineno
        _write(record)


def pytest_sessionfinish(session, exitstatus):
    _write({"event": "finished", "exitstatus": int(exitstatus)})
