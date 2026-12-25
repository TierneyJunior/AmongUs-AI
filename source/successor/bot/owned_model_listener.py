"""Windows listener ownership check; no process mutation."""
import ctypes as C
import socket

def require_listener(pid,port=11434):
    class Row(C.Structure):
        _fields_=[(n,C.c_uint32) for n in ('state','local_addr','local_port','remote_addr','remote_port','pid')]
    api=C.WinDLL('iphlpapi',use_last_error=True).GetExtendedTcpTable
    api.argtypes=[C.c_void_p,C.POINTER(C.c_uint32),C.c_bool,C.c_uint32,C.c_uint32,C.c_uint32]
    api.restype=C.c_uint32
    size=C.c_uint32()
    if api(None,C.byref(size),False,2,5,0)!=122 or not 4<=size.value<=1048576:
        raise ValueError('listener table unavailable')
    buf=C.create_string_buffer(size.value)
    if api(buf,C.byref(size),False,2,5,0)!=0:raise ValueError('listener table changed/unavailable')
    count=C.c_uint32.from_buffer(buf).value
    if count>(size.value-4)//C.sizeof(Row):raise ValueError('listener table bounds')
    owners=[]
    for index in range(count):
        row=Row.from_buffer(buf,4+index*C.sizeof(Row))
        if row.state==2 and socket.ntohs(row.local_port&65535)==port:
            owners.append((socket.inet_ntoa(row.local_addr.to_bytes(4,'little')),row.pid))
    if owners!=[('127.0.0.1',pid)]:raise ValueError('listener ownership differs')
