"""Encoding, hashing, proof-of-work and P-256 verification helpers."""

from __future__ import annotations

import base64
import hashlib
import re

from cryptography.exceptions import InvalidSignature
from cryptography.hazmat.primitives import hashes
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives.asymmetric.utils import encode_dss_signature

_B64URL_RE = re.compile(r"^[A-Za-z0-9_-]+$")


class CryptoError(ValueError):
    """Raised for malformed keys, signatures or encodings."""


def b64url_encode(data: bytes) -> str:
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode("ascii")


def b64url_decode(value: str) -> bytes:
    """Decode unpadded base64url, rejecting padding and foreign characters."""
    if not isinstance(value, str) or not value or "=" in value:
        raise CryptoError("invalid base64url")
    if not _B64URL_RE.fullmatch(value):
        raise CryptoError("invalid base64url")
    padded = value + "=" * (-len(value) % 4)
    try:
        return base64.urlsafe_b64decode(padded.encode("ascii"))
    except Exception as exc:  # binascii.Error et al.
        raise CryptoError("invalid base64url") from exc


def sha256_b64url(data: bytes) -> str:
    return b64url_encode(hashlib.sha256(data).digest())


def load_public_key(public_key_b64url: str) -> ec.EllipticCurvePublicKey:
    raw = b64url_decode(public_key_b64url)
    if len(raw) != 65 or raw[0] != 0x04:
        raise CryptoError("public key must be 65-byte uncompressed P-256")
    try:
        key = ec.EllipticCurvePublicKey.from_encoded_point(ec.SECP256R1(), raw)
    except ValueError as exc:
        raise CryptoError("invalid P-256 point") from exc
    return key


def key_id_for(public_key_b64url: str) -> str:
    """Stable public key identifier: first 16 bytes of SHA-256(raw point)."""
    raw = b64url_decode(public_key_b64url)
    if len(raw) != 65 or raw[0] != 0x04:
        raise CryptoError("public key must be 65-byte uncompressed P-256")
    return hashlib.sha256(raw).hexdigest()[:32]


def verify_p256(
    public_key_b64url: str,
    message: bytes,
    signature_b64url: str,
) -> bool:
    """Verify a raw IEEE P1363 r||s signature over SHA-256(message)."""
    try:
        raw_sig = b64url_decode(signature_b64url)
    except CryptoError:
        return False
    if len(raw_sig) != 64:
        return False
    r = int.from_bytes(raw_sig[:32], "big")
    s = int.from_bytes(raw_sig[32:], "big")
    if r == 0 or s == 0:
        return False
    try:
        key = load_public_key(public_key_b64url)
    except CryptoError:
        return False
    der = encode_dss_signature(r, s)
    try:
        key.verify(der, message, ec.ECDSA(hashes.SHA256()))
        return True
    except InvalidSignature:
        return False
    except Exception:  # noqa: BLE001 - any backend failure means invalid
        return False


def _leading_zero_bits(digest: bytes) -> int:
    bits = 0
    for byte in digest:
        if byte == 0:
            bits += 8
            continue
        bits += 8 - byte.bit_length()
        break
    return bits


def pow_digest(challenge_id: str, candidate: str) -> bytes:
    """SHA-256(ASCII(challenge_id) || ':' || ASCII(candidate))."""
    return hashlib.sha256(f"{challenge_id}:{candidate}".encode("ascii")).digest()


def pow_ok(challenge_id: str, candidate: str, difficulty: int) -> bool:
    if not (0 <= difficulty <= 256):
        return False
    return _leading_zero_bits(pow_digest(challenge_id, candidate)) >= difficulty
