import base64
import hashlib

from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives.asymmetric.utils import decode_dss_signature

from fineq_reports import crypto


def b64url(data: bytes) -> str:
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode("ascii")


def make_key():
    private = ec.generate_private_key(ec.SECP256R1())
    raw = private.public_key().public_bytes(
        serialization.Encoding.X962,
        serialization.PublicFormat.UncompressedPoint,
    )
    return private, b64url(raw)


def sign(private, message: bytes) -> str:
    der = private.sign(message, ec.ECDSA(hashes.SHA256()))
    r, s = decode_dss_signature(der)
    return b64url(r.to_bytes(32, "big") + s.to_bytes(32, "big"))


def solve_pow(challenge_id: str, difficulty: int) -> str:
    for i in range(2_000_000):
        candidate = format(i, "x")
        if crypto.pow_ok(challenge_id, candidate, difficulty):
            return candidate
    raise AssertionError("pow not solved")


def sha256_b64(data: bytes) -> str:
    return b64url(hashlib.sha256(data).digest())
