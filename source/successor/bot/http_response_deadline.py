"""Interrupt local HTTP writes and response reads at an absolute deadline.

The caller connects with a socket timeout before arming the watchdog. This is
an operational bound, not a hard real-time scheduling guarantee.
"""
import socket
import threading
import time


def arm(connection, deadline):
    sock = connection.sock
    if sock is None:
        return None

    def interrupt():
        try:
            sock.shutdown(socket.SHUT_RDWR)
        except OSError:
            pass

    timer = threading.Timer(max(0.0, deadline - time.monotonic()), interrupt)
    timer.daemon = True
    timer.start()
    return timer
