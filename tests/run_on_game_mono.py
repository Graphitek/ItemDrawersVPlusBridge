"""Runs Tests.exe on the Mono runtime that ships with Valheim. Usage: python run_on_game_mono.py [Valheim folder]"""
import ctypes, os, sys

STUBS = [
    "UnityEngine.Animator::StringToHash_Injected",
    "UnityEngine.Shader::PropertyToID_Injected",
    "UnityEngine.Shader::TagToID_Injected",
    "UnityEngine.LayerMask::NameToLayer_Injected",
    "UnityEngine.LayerMask::GetMask_Injected",
    "UnityEngine.Object::GetOffsetOfInstanceIDInCPlusPlusObject",
    "UnityEngine.Time::get_time",
]

game = sys.argv[1] if len(sys.argv) > 1 else r"D:\Steam\steamapps\common\Valheim"
os.environ["VALHEIM_DIR"] = game
exe = os.path.join(os.path.dirname(os.path.abspath(__file__)), "bin", "Release", "net472", "Tests.exe").encode()
mono_dir = os.path.join(game, "MonoBleedingEdge")
mono = ctypes.CDLL(os.path.join(mono_dir, "EmbedRuntime", "mono-2.0-bdwgc.dll"))
for name, res, args in [
    ("mono_set_assemblies_path", None, [ctypes.c_char_p]),
    ("mono_config_parse", None, [ctypes.c_char_p]),
    ("mono_jit_init_version", ctypes.c_void_p, [ctypes.c_char_p, ctypes.c_char_p]),
    ("mono_domain_assembly_open", ctypes.c_void_p, [ctypes.c_void_p, ctypes.c_char_p]),
    ("mono_jit_exec", ctypes.c_int, [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_int, ctypes.POINTER(ctypes.c_char_p)]),
]:
    f = getattr(mono, name); f.restype = res; f.argtypes = args
mono.mono_set_assemblies_path(os.path.join(game, "valheim_Data", "Managed").encode())
mono.mono_config_parse(None)
domain = mono.mono_jit_init_version(b"bridge-tests", b"v4.0.30319")

# Stand-ins for the engine calls that game type initializers make.
zero = ctypes.CFUNCTYPE(ctypes.c_int64)(lambda: 0)
mono.mono_add_internal_call.restype = None
mono.mono_add_internal_call.argtypes = [ctypes.c_char_p, ctypes.c_void_p]
for call in STUBS:
    mono.mono_add_internal_call(call.encode(), ctypes.cast(zero, ctypes.c_void_p))

assembly = mono.mono_domain_assembly_open(domain, exe)
if not assembly:
    sys.exit("could not open Tests.exe; build it first")
code = mono.mono_jit_exec(domain, assembly, 1, (ctypes.c_char_p * 1)(exe))
sys.stdout.flush()
os._exit(code & 0xFF)
