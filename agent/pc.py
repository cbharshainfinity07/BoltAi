"""How much memory this PC has: Bolt uses more on a roomy one, and still does everything on a small one."""
import os

ROOMY_GB = 12        # PCs with less memory than this unload what isn't needed while Bolt only listens for "Hey Bolt"


def memory_gb() -> float:
    """BOLT_TEST_MEMORY_GB pretends, for tests."""
    if v := os.environ.get("BOLT_TEST_MEMORY_GB"):
        return float(v)
    import ctypes
    kb = ctypes.c_ulonglong(0)
    if os.name != "nt":
        return os.sysconf("SC_PAGE_SIZE") * os.sysconf("SC_PHYS_PAGES") / 1024 ** 3
    return kb.value / 1024 ** 2 if ctypes.windll.kernel32.GetPhysicallyInstalledSystemMemory(ctypes.byref(kb)) and kb.value else 8.0


def words(text: str) -> str:
    """Heard words for this program's log: only how long they were, except in tests. A message or a phone number is nobody else's business."""
    return repr(text) if "BOLT_TEST_MIC" in os.environ else f"({len(text)} characters)"
