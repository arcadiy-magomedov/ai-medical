using System.Runtime.InteropServices;

namespace AiMedical.Storage.Charts;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct RgbaColor(byte R, byte G, byte B, byte A = 255);
