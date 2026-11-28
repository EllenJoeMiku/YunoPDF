"""启动发布版 exe，验证窗口出现并可绘制。

平台限制：本环境不能读图，也不便做 UI 自动化，
因此只验证「进程存活 + 窗口可见 + 标题正确 + 无 crash.log」。
"""
import ctypes
import ctypes.wintypes as wt
import os
import subprocess
import sys
import time

WS = r"C:\Users\ayano\Documents\deepseek-harness\default-workspace"
EXE = os.path.join(WS, "dist", "portable", "YunoPDF.exe")
PDF = os.path.join(WS, "shots", "sample.pdf")

user32 = ctypes.WinDLL("user32", use_last_error=True)

EnumWindowsProc = ctypes.WINFUNCTYPE(wt.BOOL, wt.HWND, wt.LPARAM)


def windows_of(pid):
    found = []

    def cb(hwnd, _):
        p = wt.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(p))
        if p.value == pid and user32.IsWindowVisible(hwnd):
            n = user32.GetWindowTextLengthW(hwnd)
            buf = ctypes.create_unicode_buffer(n + 1)
            user32.GetWindowTextW(hwnd, buf, n + 1)
            found.append((hwnd, buf.value))
        return True

    user32.EnumWindows(EnumWindowsProc(cb), 0)
    return found


def main():
    if not os.path.exists(EXE):
        print(f"[FAIL] 找不到 {EXE}")
        return 1

    crash = os.path.join(os.environ.get("LOCALAPPDATA", WS), "YunoPDF", "crash.log")
    if os.path.exists(crash):
        os.remove(crash)

    args = [EXE] + ([PDF] if os.path.exists(PDF) else [])
    proc = subprocess.Popen(args, cwd=os.path.dirname(EXE))

    ok = True
    try:
        wins = []
        for _ in range(30):
            time.sleep(0.4)
            if proc.poll() is not None:
                break
            wins = windows_of(proc.pid)
            if wins:
                break

        if proc.poll() is not None:
            print(f"[FAIL] 进程提前退出，exit={proc.returncode}")
            return 1
        print(f"[PASS] 进程存活 pid={proc.pid}")

        if wins:
            for hwnd, title in wins:
                print(f"[PASS] 窗口可见 hwnd=0x{hwnd:X} 标题={title!r}")
                if "YunoPDF" not in title:
                    ok = False
                    print("[FAIL] 窗口标题不含 YunoPDF")
        else:
            ok = False
            print("[FAIL] 未找到可见窗口")

        time.sleep(3.0)
        print(f"[PASS] 3 秒后仍存活" if proc.poll() is None else "[FAIL] 3 秒后退出了")
        if proc.poll() is not None:
            ok = False

        if os.path.exists(crash):
            ok = False
            print("[FAIL] 出现 crash.log：")
            with open(crash, encoding="utf-8") as f:
                print(f.read()[:2000])
        else:
            print("[PASS] 无 crash.log")
    finally:
        if proc.poll() is None:
            proc.kill()
            proc.wait(timeout=10)

    print("ALL PASS" if ok else "FAILED")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())