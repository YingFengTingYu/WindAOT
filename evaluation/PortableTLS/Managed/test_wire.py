"""Diagnostic requirements for the wrong-certificate-usage wire test."""
import unittest

from check_wire import eku_rejection


class EkuRejection(unittest.TestCase):
    peer = "PASS peer ended handshake "
    server = peer + "Mbed TLS failed (native -28160, certificate flags 0)."
    client = "PASS certificate rejected eku Authentication failed."
    eof = "PASS client transport ended during handshake"

    def test_unspecified_failures_do_not_pass(self):
        for role in ("native", "stock"):
            for version in ("12", "13"):
                for server in ("", self.peer + "connection reset", self.peer + "Mbed TLS failed (native -30592, certificate flags 0)."):
                    with self.subTest(role=role, version=version, server=server):
                        self.assertIsNone(eku_rejection(role, version, self.client, server))

    def test_server_diagnostic_is_distinct_from_client_validation(self):
        for role in ("native", "stock"):
            for version in ("12", "13"):
                self.assertTrue(eku_rejection(role, version, self.client, self.server).startswith("server"))
                self.assertIsNone(eku_rejection(role, version, "", self.server))

    def test_eof_requires_both_stock_tls13_and_server_diagnostic(self):
        self.assertTrue(eku_rejection("stock", "13", self.eof, self.server).startswith("server"))
        self.assertIsNone(eku_rejection("native", "13", self.eof, self.server))
        self.assertIsNone(eku_rejection("stock", "12", self.eof, self.server))
        self.assertIsNone(eku_rejection("stock", "13", self.eof, self.peer + "unrelated error"))

    def test_client_evidence_requires_the_usage_error(self):
        alert = self.peer + "fatal alert"
        native = self.client + " certificate flags "
        self.assertTrue(eku_rejection("native", "12", native + "4100", alert).startswith("client"))
        self.assertIsNone(eku_rejection("native", "12", native + "4", alert))
        self.assertTrue(eku_rejection("stock", "13", self.client + " NotValidForUsage", alert).startswith("client"))
        self.assertIsNone(eku_rejection("stock", "13", self.client + " PartialChain", alert))


if __name__ == "__main__":
    unittest.main()
