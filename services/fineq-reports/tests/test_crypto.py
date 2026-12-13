import hashlib

import pytest

from fineq_reports import crypto

from .helpers import b64url, make_key, sign, solve_pow


def test_signature_roundtrip_and_tamper():
    private, public = make_key()
    message = b"FQ1\nPOST\nexample\n"
    signature = sign(private, message)
    assert crypto.verify_p256(public, message, signature)
    assert not crypto.verify_p256(public, message + b"x", signature)
    assert not crypto.verify_p256(public, message, signature[:-2] + "AA")

    _other_private, other_public = make_key()
    assert not crypto.verify_p256(other_public, message, signature)


def test_signature_must_be_64_bytes():
    _, public = make_key()
    assert not crypto.verify_p256(public, b"x", b64url(b"\x01" * 63))
    assert not crypto.verify_p256(public, b"x", b64url(b"\x01" * 65))
    assert not crypto.verify_p256(public, b"x", "")


def test_zero_signature_rejected():
    _, public = make_key()
    assert not crypto.verify_p256(public, b"x", b64url(b"\x00" * 64))


def test_base64url_rejects_padding_and_bad_chars():
    with pytest.raises(crypto.CryptoError):
        crypto.b64url_decode("abcd=")
    with pytest.raises(crypto.CryptoError):
        crypto.b64url_decode("ab+/")
    assert crypto.b64url_decode(b64url(b"hello")) == b"hello"


def test_key_id_is_stable_and_32_hex():
    _, public = make_key()
    first = crypto.key_id_for(public)
    assert first == crypto.key_id_for(public)
    assert len(first) == 32
    int(first, 16)


def test_pow_accepts_solution_and_rejects_other_challenge():
    challenge = "0123456789abcdef0123456789abcdef"
    candidate = solve_pow(challenge, 12)
    assert crypto.pow_ok(challenge, candidate, 12)
    assert not crypto.pow_ok("f" * 32, candidate, 12)
    assert not crypto.pow_ok(challenge, candidate, 64)


def test_pow_leading_zero_bits_definition():
    # A digest that starts with 0x00 0x0f has 12 leading zero bits.
    digest = bytes([0x00, 0x0F]) + b"\x00" * 30
    bits = 0
    for byte in digest:
        if byte == 0:
            bits += 8
            continue
        bits += 8 - byte.bit_length()
        break
    assert bits == 12


def test_sha256_b64url_matches_manual():
    assert crypto.sha256_b64url(b"abc") == b64url(hashlib.sha256(b"abc").digest())
