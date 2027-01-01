using System.Numerics;

var random = new Random(346);
foreach (var width in new[] { 1, 7, 8, 31, 32, 33, 65, 93 })
{
    const int height = 37;
    var first = new byte[width * height * 4];
    var last = new byte[first.Length];
    var result = new byte[first.Length];
    random.NextBytes(first);
    random.NextBytes(last);
    foreach (int weight in new[] { 0, 1, 85, 128, 193, 255, 256 })
    {
        WandInterpolation.Render(first, last, result, width, height, weight / 256d, false);
        for (int i = 0; i < result.Length; ++i)
        {
            int value = (first[i] * (256 - weight) + last[i] * weight + 128) >> 8;
            if (result[i] != value) throw new InvalidDataException($"Mismatch for {width}/{weight}/{i}");
        }
    }
}
Console.WriteLine($"PASS 56 BGRA fixtures, hardware vectors={Vector.IsHardwareAccelerated}");
