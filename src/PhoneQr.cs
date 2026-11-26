using System;
using System.Drawing;
using QRCoder;

namespace AmplifierTuner
{
    internal static class PhoneQr
    {
        public static string PairingUrl(string address, string code)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(code ?? "", "^[0-9A-Fa-f]{10}$"))
                throw new ArgumentException("A valid pairing code is required.");
            var uri = new UriBuilder(address);
            if (uri.Scheme != "http") throw new ArgumentException("A local HTTP address is required.");
            // A fragment reaches the page but is not sent in HTTP requests or
            // Referer headers. The phone removes it before starting pairing.
            uri.Fragment = "pair=" + Uri.EscapeDataString(code);
            return uri.Uri.AbsoluteUri;
        }

        public static Bitmap Create(string address, int pixelsPerModule)
        {
            Uri uri;
            if (!Uri.TryCreate(address, UriKind.Absolute, out uri) || uri.Scheme != "http")
                throw new ArgumentException("A local HTTP address is required for the phone QR code.");
            if (pixelsPerModule < 1 || pixelsPerModule > 20) throw new ArgumentOutOfRangeException("pixelsPerModule");
            // Generate entirely offline, including the standard quiet zone.
            using (QRCodeData data = QRCodeGenerator.GenerateQrCode(address, QRCodeGenerator.ECCLevel.M))
            using (var qr = new QRCode(data)) return qr.GetGraphic(pixelsPerModule);
        }
    }
}
