from fineq_reports.canonical import enroll_string, report_string

HOST = "reports.fineq.puriteum.com"
CHALLENGE = "0123456789abcdef0123456789abcdef"
CANDIDATE = "00ff"
PUBKEY = "A" * 87
BODY_HASH = "Zm9vYmFy"
INSTALL = "6f1c4b1e-0d38-4a52-9a1e-2b7f9d0c8e11"
KEY_ID = "0123456789abcdef0123456789abcdef"


def test_report_string_exact():
    value = report_string(
        BODY_HASH,
        INSTALL,
        KEY_ID,
        1_766_000_000,
        "abcdefghijklmnop",
        7,
        "idem-key-0001",
    )
    assert value == (
        "FQ1\n"
        "POST\n"
        "reports.fineq.puriteum.com\n"
        "/v1/reports\n"
        "Zm9vYmFy\n"
        f"{INSTALL}\n"
        f"{KEY_ID}\n"
        "1766000000\n"
        "abcdefghijklmnop\n"
        "7\n"
        "idem-key-0001\n"
    ).encode("ascii")
    assert value.endswith(b"\n")
    assert b"\r" not in value


def test_enroll_string_exact():
    value = enroll_string(CHALLENGE, CANDIDATE, PUBKEY)
    assert value == (
        "FQ1\n"
        "POST\n"
        "reports.fineq.puriteum.com\n"
        "/v1/enroll\n"
        f"{CHALLENGE}\n"
        f"{CANDIDATE}\n"
        f"{PUBKEY}\n"
    ).encode("ascii")


def test_host_override_is_used():
    value = report_string(
        BODY_HASH, INSTALL, KEY_ID, 1, "n" * 16, 1, "idem-key-0001", host="x.test"
    )
    assert value.split(b"\n")[2] == b"x.test"
