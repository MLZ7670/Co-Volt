"""任务栏右键菜单（Jump List）任务项：用 ctypes 直接调用 Shell COM 接口写入。"""
from __future__ import annotations

import ctypes
import os
import sys
from ctypes import (
    POINTER, Structure, WINFUNCTYPE, byref, c_int, c_ubyte, c_uint, c_ulong, c_ushort, c_void_p,
    c_wchar_p,
)

HRESULT = ctypes.c_long
ole32 = ctypes.windll.ole32

CLSID_DESTINATION_LIST = "{77f10cf0-3db5-4966-b520-b7c54fd35ed6}"
IID_CUSTOM_DESTINATION_LIST = "{6332debf-87b5-4670-90c0-5e57b408a49e}"
CLSID_SHELL_LINK = "{00021401-0000-0000-C000-000000000046}"
IID_SHELL_LINK_W = "{000214F9-0000-0000-C000-000000000046}"
CLSID_OBJECT_COLLECTION = "{2d3468c1-36a7-43b6-ac24-d3f02fd9607a}"
IID_OBJECT_COLLECTION = "{5632b1a4-e38a-400a-928a-d4cd63230295}"
IID_OBJECT_ARRAY = "{92CA9DCD-5622-4BBA-A805-5E9F541BD8C9}"
IID_PROPERTY_STORE = "{886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99}"
PKEY_TITLE_FMTID = "{F29F85E0-4FF9-1068-AB91-08002B27B3D9}"


class GUID(Structure):
    _fields_ = [
        ("Data1", c_ulong), ("Data2", c_ushort), ("Data3", c_ushort), ("Data4", c_ubyte * 8),
    ]


class PROPERTYKEY(Structure):
    _fields_ = [("fmtid", GUID), ("pid", c_ulong)]


class PROPVARIANT(Structure):
    _fields_ = [
        ("vt", c_ushort), ("r1", c_ushort), ("r2", c_ushort), ("r3", c_ushort),
        ("pwszVal", c_wchar_p),
    ]


def _guid(text):
    value = GUID()
    if ole32.CLSIDFromString(c_wchar_p(text), byref(value)) != 0:
        raise OSError("CLSIDFromString 失败: " + text)
    return value


def _call(ptr, index, argtypes, *args):
    vtable = ctypes.cast(c_void_p(ptr), POINTER(POINTER(c_void_p)))[0]
    func = WINFUNCTYPE(HRESULT, c_void_p, *argtypes)(vtable[index])
    return func(ptr, *args)


def _release(ptr):
    if ptr:
        _call(ptr, 2, [])


def _create(clsid, iid):
    out = c_void_p()
    hr = ole32.CoCreateInstance(byref(_guid(clsid)), None, 1, byref(_guid(iid)), byref(out))
    if hr != 0 or not out.value:
        return 0
    return out.value


def _query_interface(ptr, iid_text):
    iid = _guid(iid_text)
    out = c_void_p()
    hr = _call(ptr, 0, [POINTER(GUID), POINTER(c_void_p)], byref(iid), byref(out))
    return out.value if hr == 0 else 0


def _set_title(link, title):
    store = _query_interface(link, IID_PROPERTY_STORE)
    if not store:
        return
    key = PROPERTYKEY(_guid(PKEY_TITLE_FMTID), 2)
    value = PROPVARIANT()
    value.vt = 31  # VT_LPWSTR
    value.pwszVal = title
    _call(store, 6, [POINTER(PROPERTYKEY), POINTER(PROPVARIANT)], byref(key), byref(value))
    _call(store, 7, [])
    _release(store)


def _launcher(extra_args):
    """返回 (可执行文件, 参数, 工作目录)；源码运行时走 pythonw + 脚本。"""
    if getattr(sys, "frozen", False):
        exe = sys.executable
        return exe, extra_args, os.path.dirname(exe)
    exe = sys.executable
    pythonw = os.path.join(os.path.dirname(exe), "pythonw.exe")
    if os.path.exists(pythonw):
        exe = pythonw
    script = os.path.abspath(sys.argv[0])
    args = f'"{script}" {extra_args}'.strip()
    return exe, args, os.path.dirname(script)


def set_tasks(app_id, tasks):
    """把任务写入任务栏右键菜单；tasks = [(显示名称, 命令行参数)]，失败返回 False。"""
    icon = _launcher("")[0]
    init_hr = ole32.CoInitialize(None)
    list_ptr = 0
    coll_ptr = 0
    try:
        list_ptr = _create(CLSID_DESTINATION_LIST, IID_CUSTOM_DESTINATION_LIST)
        if not list_ptr:
            return False
        _call(list_ptr, 3, [c_wchar_p], app_id)  # SetAppID
        min_slots = c_uint()
        removed = c_void_p()
        iid_array = _guid(IID_OBJECT_ARRAY)
        hr = _call(list_ptr, 4, [POINTER(c_uint), POINTER(GUID), POINTER(c_void_p)],
                   byref(min_slots), byref(iid_array), byref(removed))  # BeginList
        if removed.value:
            _release(removed.value)
        if hr < 0:
            return False
        coll_ptr = _create(CLSID_OBJECT_COLLECTION, IID_OBJECT_COLLECTION)
        if not coll_ptr:
            _call(list_ptr, 11, [])  # AbortList
            return False
        for title, extra in tasks:
            link = _create(CLSID_SHELL_LINK, IID_SHELL_LINK_W)
            if not link:
                continue
            task_exe, task_args, task_dir = _launcher(extra)
            _call(link, 20, [c_wchar_p], task_exe)        # SetPath
            _call(link, 9, [c_wchar_p], task_dir)         # SetWorkingDirectory
            _call(link, 11, [c_wchar_p], task_args)       # SetArguments
            _call(link, 7, [c_wchar_p], title)            # SetDescription
            _call(link, 17, [c_wchar_p, c_int], icon, 0)  # SetIconLocation
            _set_title(link, title)
            _call(coll_ptr, 5, [c_void_p], link)          # AddObject
            _release(link)
        if _call(list_ptr, 7, [c_void_p], coll_ptr) < 0:  # AddUserTasks
            _call(list_ptr, 11, [])
            return False
        ok = _call(list_ptr, 8, []) >= 0                  # CommitList
        if not ok:
            _call(list_ptr, 11, [])
        return ok
    except Exception:
        try:
            if list_ptr:
                _call(list_ptr, 11, [])
        except Exception:
            pass
        return False
    finally:
        if coll_ptr:
            _release(coll_ptr)
        if list_ptr:
            _release(list_ptr)
        if init_hr in (0, 1):
            ole32.CoUninitialize()
