"""Windows-session controller exclusion. Import/construction perform no I/O."""
import os
import threading

NAME=r'Local\EHR-AI-Controller-v1'
_gate=threading.Lock()
_held=False

class ControllerAlreadyRunning(RuntimeError):pass

class ControllerOwner:
    def __init__(self):self._handle=None;self._thread=None;self._api=None
    def __enter__(self):
        global _held
        import ctypes as C
        from ctypes import wintypes as W
        if os.name!='nt':raise RuntimeError('controller ownership requires Windows')
        with _gate:
            if _held:raise ControllerAlreadyRunning('Another controller is already active in this process')
            api=C.WinDLL('kernel32',use_last_error=True)
            api.CreateMutexW.argtypes=[W.LPVOID,W.BOOL,W.LPCWSTR];api.CreateMutexW.restype=W.HANDLE
            api.WaitForSingleObject.argtypes=[W.HANDLE,W.DWORD];api.WaitForSingleObject.restype=W.DWORD
            api.ReleaseMutex.argtypes=[W.HANDLE];api.ReleaseMutex.restype=W.BOOL
            api.CloseHandle.argtypes=[W.HANDLE];api.CloseHandle.restype=W.BOOL
            handle=api.CreateMutexW(None,False,NAME)
            if not handle:raise OSError(C.get_last_error(),'controller mutex creation failed')
            result=api.WaitForSingleObject(handle,0)
            if result!=0:
                if result==0x80:api.ReleaseMutex(handle)
                api.CloseHandle(handle)
                if result==258:raise ControllerAlreadyRunning('Another controller is already active in this Windows session')
                raise RuntimeError('controller ownership unavailable; prior cleanup may be unverified')
            self._api,self._handle,self._thread=api,handle,threading.get_ident()
            _held=True
        return self
    def __exit__(self,*_):
        global _held
        with _gate:
            if self._handle is None:return
            if threading.get_ident()!=self._thread:raise RuntimeError('controller owner must close on its acquiring thread')
            handle=self._handle
            if not self._api.ReleaseMutex(handle):raise RuntimeError('controller ownership release failed')
            if not self._api.CloseHandle(handle):raise RuntimeError('controller ownership handle cleanup failed')
            self._handle=None;self._thread=None;_held=False
