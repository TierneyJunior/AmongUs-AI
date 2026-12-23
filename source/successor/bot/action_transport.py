"""Bounded local action I/O with a generation-fenced send and uncertain ACKs."""
from __future__ import annotations
import json
import math
import socket
import time
from acceptance_session import emit


def _check_social_request(port, packet):
    action = packet.get('action')
    if action == 'cast_vote':
        player = packet.get('targetPlayerId')
        skip = packet.get('target') == 'skip' and player is None
        named = packet.get('target') is None and type(player) is int and 0 <= player <= 255
        if port != 47784 or not (skip or named):
            raise ValueError('invalid vote request')
    if action in ('send_chat', 'share_task_update') and port != 47785:
        raise ValueError('invalid chat endpoint')


def _social_reply(port, request, result):
    """Match the success shapes emitted by VoteActionServer and ChatActionServer."""
    action = request.get('action')
    if action not in ('cast_vote', 'send_chat', 'share_task_update'):
        return
    if type(result.get('ok')) is not bool:
        raise ValueError('invalid social acknowledgement')
    if not result['ok'] and set(result) == {'ok', 'error'} and type(result['error']) is str and result['error']:
        return
    if action == 'cast_vote':
        player = request.get('targetPlayerId')
        if (not result['ok'] or set(result) != {'ok', 'queued', 'target', 'targetPlayerId'}
                or result['queued'] != action or result['target'] != request.get('target')
                or type(result['targetPlayerId']) is not type(player) or result['targetPlayerId'] != player):
            raise ValueError('invalid vote acknowledgement')
        return
    if type(result.get('port')) is int and result['port'] == port:
        if set(result) == {'ok', 'queued', 'port'} and result['ok'] and result['queued'] == action:
            return
        if (set(result) == {'ok', 'result', 'port'} and type(result['result']) is str
                and result['result'] and result['ok'] == (result['result'] == 'accepted')):
            return
    raise ValueError('invalid chat acknowledgement')


def read_ack(sock, port, request, remaining, check=lambda: None):
    """Read exactly one bounded reply. The byte ceiling includes the newline."""
    from local_model_setup import strict_json
    limit = 1024 * 1024
    data = bytearray()
    while True:
        check()
        if len(data) >= limit:
            raise ValueError('action acknowledgement too large')
        sock.settimeout(remaining())
        chunk = sock.recv(min(65536, limit - len(data)))
        if not chunk:
            raise ConnectionError('action acknowledgement incomplete')
        end = chunk.find(b'\n')
        if end >= 0:
            if end != len(chunk) - 1:
                raise ValueError('unexpected action reply bytes')
            data.extend(chunk[:end])
            break
        data.extend(chunk)
    remaining()
    try:
        result = strict_json(data.decode('utf-8'))
    except (ValueError, RecursionError):
        raise ValueError('invalid action acknowledgement') from None
    if type(result) is not dict:
        raise ValueError('invalid action acknowledgement')
    _social_reply(port, request, result)
    check()
    remaining()
    return result


def request(port, payload, *, host='127.0.0.1', timeout=2.0, check=lambda:None, dispatch=None, observer=None, pre_dispatch_check=None):
    if host not in ('127.0.0.1','localhost','::1') or type(port) is not int or not 1<=port<=65535:
        raise ValueError('invalid local action endpoint')
    if type(timeout) not in (int,float) or not math.isfinite(timeout) or not 0<timeout<=5:
        raise ValueError('invalid action timeout')
    check()
    deadline=time.monotonic()+timeout
    def remaining():
        value=deadline-time.monotonic()
        if value<=0:raise TimeoutError()
        return value
    # Freeze the scalar action and target fields before dispatch callbacks run.
    packet=dict(payload)
    _check_social_request(port, packet)
    wire=json.dumps(packet,separators=(',',':'),allow_nan=False).encode()+b'\n'
    attempted=False;sent=False;acknowledged=False
    try:
        with socket.create_connection((host,port),timeout=remaining()) as sock:
            sock.settimeout(remaining())
            # Evidence can block on I/O/locks. Keep it outside the generation
            # fence so cancellation can proceed, then recheck at the actual send.
            check();attempted=True;emit(observer, "dispatch")
            # Optional bounded preparation reads stay OUTSIDE the generation
            # fence. The send still rechecks non-I/O authority inside it.
            if pre_dispatch_check is not None:pre_dispatch_check()
            def send():
                nonlocal sent
                # Socket setup may yield. Recheck authority and the deadline
                # after it, before recording a possibly transmitted request.
                sock.settimeout(remaining())
                check()
                remaining()
                sent=True
                sock.sendall(wire)
            dispatch(send) if dispatch is not None else send()
            result=read_ack(sock,port,packet,remaining,check)
            status = 'rejected' if result.get('ok') is False else ('queued' if result.get('ok') is True and (result.get('queued') is True or isinstance(result.get('queued'), str) and bool(result['queued'])) else 'unknown')
            emit(observer, 'ack', status);acknowledged=True
            if result.get('ok') is False:raise RuntimeError('action rejected')
            return result
    except (OSError,ValueError,UnicodeError,RecursionError):
        raise RuntimeError('action acknowledgement unavailable; outcome uncertain') from None
    finally:
        if attempted and not acknowledged:emit(observer, 'ack', 'unknown' if sent else 'not_sent')
