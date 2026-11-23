"""app.cpus: thread pools are sized by the container's CPU quota, never the host's count."""

from app import cpus


def _files(tmp_path, v2=None, v1=None):
    paths = {"v2": tmp_path / "cpu.max", "v1_quota": tmp_path / "quota", "v1_period": tmp_path / "period"}
    if v2 is not None:
        paths["v2"].write_text(v2)
    if v1 is not None:
        paths["v1_quota"].write_text(v1[0])
        paths["v1_period"].write_text(v1[1])
    return paths


def test_cgroup_v2_quota(tmp_path):
    assert cpus.quota(**_files(tmp_path, v2="800000 100000\n")) == 8.0


def test_cgroup_v2_without_a_limit(tmp_path):
    assert cpus.quota(**_files(tmp_path, v2="max 100000\n")) is None


def test_cgroup_v1_quota(tmp_path):
    assert cpus.quota(**_files(tmp_path, v1=("250000\n", "100000\n"))) == 2.5


def test_cgroup_v1_without_a_limit(tmp_path):
    assert cpus.quota(**_files(tmp_path, v1=("-1\n", "100000\n"))) is None


def test_no_cgroup_files(tmp_path):
    assert cpus.quota(**_files(tmp_path)) is None


def test_available_is_the_quota_rounded_up_under_a_bigger_host(monkeypatch):
    monkeypatch.setattr(cpus, "seen", lambda: 48)
    monkeypatch.setattr(cpus, "quota", lambda: 7.5)
    assert cpus.available() == 8


def test_available_never_exceeds_what_the_process_is_scheduled_on(monkeypatch):
    monkeypatch.setattr(cpus, "seen", lambda: 4)
    monkeypatch.setattr(cpus, "quota", lambda: 8.0)
    assert cpus.available() == 4


def test_available_without_a_quota_is_what_is_seen(monkeypatch):
    monkeypatch.setattr(cpus, "seen", lambda: 6)
    monkeypatch.setattr(cpus, "quota", lambda: None)
    assert cpus.available() == 6


def test_available_is_at_least_one(monkeypatch):
    monkeypatch.setattr(cpus, "seen", lambda: 4)
    monkeypatch.setattr(cpus, "quota", lambda: 0.2)
    assert cpus.available() == 1
