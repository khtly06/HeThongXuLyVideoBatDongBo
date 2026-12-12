namespace MediaApi.Validation;

public static class VideoSignatureValidator
{
    public static VideoFormat? Detect(byte[] header, int length)
    {
        if (length >= 12 && header.AsSpan(4, 4).SequenceEqual("ftyp"u8))
        {
            var brand = header.AsSpan(8, 4);
            if (brand.SequenceEqual("qt  "u8))
            {
                return new VideoFormat(".mov", "video/quicktime");
            }

            if (IsMp4VideoBrand(brand))
            {
                return new VideoFormat(".mp4", "video/mp4");
            }
        }

        if (length >= 12
            && header.AsSpan(0, 4).SequenceEqual("RIFF"u8)
            && header.AsSpan(8, 4).SequenceEqual("AVI "u8))
        {
            return new VideoFormat(".avi", "video/x-msvideo");
        }

        if (length >= 4 && header.AsSpan(0, 4).SequenceEqual(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }))
        {
            return new VideoFormat(".mkv", "video/x-matroska");
        }

        return null;
    }

    private static bool IsMp4VideoBrand(ReadOnlySpan<byte> brand) =>
        brand.SequenceEqual("isom"u8)
        || brand.SequenceEqual("iso2"u8)
        || brand.SequenceEqual("iso3"u8)
        || brand.SequenceEqual("iso4"u8)
        || brand.SequenceEqual("iso5"u8)
        || brand.SequenceEqual("iso6"u8)
        || brand.SequenceEqual("iso8"u8)
        || brand.SequenceEqual("mp41"u8)
        || brand.SequenceEqual("mp42"u8)
        || brand.SequenceEqual("avc1"u8)
        || brand.SequenceEqual("M4V "u8)
        || brand.SequenceEqual("M4VH"u8)
        || brand.SequenceEqual("M4VP"u8)
        || brand.SequenceEqual("F4V "u8)
        || brand.SequenceEqual("dash"u8)
        || brand.SequenceEqual("MSNV"u8);
}
