using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace RedTune
{
    // 01.12 (the user, after a week of reports that came without a journal and a day of «drag this file into the form»:
    // «ты заебал заниматься колхозом … делай автомат»). «Отправить отчёт» in «О программе» sends the archive of
    // Diag.LogsZip by itself: no browser, no GitHub account, nothing to drag or paste.
    //
    // Where: a file in the author's PRIVATE repository on GitHub (Repo), put there through GitHub's own API. No server of
    // the program's own: whoever has Red Tune downloaded it from GitHub, so GitHub answers on that machine.
    //
    // What keeps it safe:
    //  - the archive is encrypted here, before it leaves, with the public half of a key (KeyModulus). The private half is
    //    only on the author's machine and in no repository. What lies on GitHub cannot be read by GitHub, by anyone who
    //    gets into the repository, or by anyone who digs the sending key out of this program.
    //  - the sending key (Token) can only write files into that one repository. It is not in the sources: the build takes
    //    it from the environment or from a file beside the repository (build.ps1) and compiles it in as four pieces of
    //    text (BuiltInKey, a file the build writes outside the repository). Dug out of the exe it lets a stranger add
    //    rubbish there, nothing more; then the key is replaced.
    //    01.12, the first 0.5.10 installer: the key was an embedded resource, masked and unmasked at start with a loop.
    //    Kaspersky called the installer «HEUR:Trojan-Dropper.MSIL.Agent.gen» (0.5.9 was clean there): a hidden blob the
    //    program decodes is how a dropper carries its load. So: no resource, no decoding, plain pieces of text.
    //  - a build without the key (a fork, a pull request) sends nothing: the archive is left on the desktop.
    //
    // The file's name says what the report is from without opening it: time (UTC), the machine type, the BIOS, the
    // program's version, the kind and a short id the user is shown. No names: Diag.Clean has been over every file inside.
    static partial class Report
    {
        public const string Repo = "monimanpro/RedTune-reports";
        const string KeyModulus = "w2c/OXUWbRWhtwMr4kJTqXjTdw1covfhiLv+NKjwMjSAeN+m1rL3OBCsxMwVN6xMZOK/jmRi43Ntt1j4b0WpOdNbvGgvp9sCL1KyMW9FsWowo0JSxtBHwglfEJYAiEvQ2phCTeQpjUdA1ng6Afu8jr5hAGMrqtG3OeM7fd+rIw5EzM/SCV8EWybTtuWBIJ3CygTBfi3tk2CuArHsg5uREY4Ljz4wfupi8Khr1t3ob5AEvswOe6fZFnbBQPIV4Cq8//NVK3ib/6mbrDE/I/iqkS3hBHSGSH6WozM61O8MTsyD35gVnwhODaWgISo5Jn+bJMa1b24njKyHEq+trpNu+MAkoV3lz2MGIbjDU/x30O1wnKzubOmYP4OBi0JB7T+L9eQjlSVJX/45S14qHlnw83kAj7CaM/hIuL2FPiM/EJYGjaJ5lmC+hR/btxQIoqawFnDfYR+mL3s6N2mxwSl/GNP37C5KoWRuI5Xd5cKu9Dw2air/kGOKvABkrIT0Pdp5";
        const string KeyExponent = "AQAB";
        static readonly byte[] Magic = { (byte)'R', (byte)'T', (byte)'R', (byte)'1' };
        static string token; static bool tokenRead;

        // the key's four pieces, in the order 3rd, 1st, 4th, 2nd: the body is in a file build.ps1 writes when it has the
        // key (not in the repository); without that file the call is compiled away and the build cannot send. In pieces
        // and out of order only so that the whole key does not lie in the exe as one line of text; not a protection.
        static partial void BuiltInKey(ref string[] pieces);

        // the sending key: RT_REPORT_TOKEN for a lab run, otherwise what the build put in; null: this build cannot send
        static string Token()
        {
            if (tokenRead) return token;
            tokenRead = true;
            try
            {
                var env = Environment.GetEnvironmentVariable("RT_REPORT_TOKEN");
                if (!string.IsNullOrWhiteSpace(env)) return token = env.Trim();
                string[] p = null;
                BuiltInKey(ref p);
                if (p == null || p.Length != 4) return null;
                var t = p[1] + p[3] + p[0] + p[2];
                return token = t.Length > 10 ? t : null;
            }
            catch { return null; }
        }

        public static bool CanSend { get { return Token() != null; } }

        // RTR1 | length of the wrapped keys (2 bytes) | the two keys wrapped with RSA-OAEP-SHA256 | IV (16) |
        // AES-256-CBC of the archive | HMAC-SHA256 of everything before it (32). RedTune-devtools\reports\get.ps1 opens it.
        public static byte[] Encrypt(byte[] plain)
        {
            using (var rng = RandomNumberGenerator.Create())
            using (var aes = Aes.Create())
            {
                var keys = new byte[64];
                rng.GetBytes(keys);
                aes.KeySize = 256; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
                aes.Key = keys.Take(32).ToArray();
                aes.GenerateIV();
                byte[] body;
                using (var enc = aes.CreateEncryptor()) body = enc.TransformFinalBlock(plain, 0, plain.Length);
                byte[] wrapped;
                using (var rsa = new RSACng())
                {
                    rsa.ImportParameters(new RSAParameters { Modulus = Convert.FromBase64String(KeyModulus), Exponent = Convert.FromBase64String(KeyExponent) });
                    wrapped = rsa.Encrypt(keys, RSAEncryptionPadding.OaepSHA256);
                }
                using (var ms = new MemoryStream())
                {
                    ms.Write(Magic, 0, Magic.Length);
                    ms.Write(BitConverter.GetBytes((ushort)wrapped.Length), 0, 2);
                    ms.Write(wrapped, 0, wrapped.Length);
                    ms.Write(aes.IV, 0, aes.IV.Length);
                    ms.Write(body, 0, body.Length);
                    using (var mac = new HMACSHA256(keys.Skip(32).ToArray()))
                    {
                        var tag = mac.ComputeHash(ms.ToArray());
                        ms.Write(tag, 0, tag.Length);
                    }
                    return ms.ToArray();
                }
            }
        }

        static string Safe(string s, int most)
        {
            var sb = new StringBuilder();
            foreach (char c in s ?? "") if (c < 128 && (char.IsLetterOrDigit(c) || c == '.' || c == '-')) sb.Append(c);
            var r = sb.Length > most ? sb.ToString(0, most) : sb.ToString();
            return r.Length == 0 ? "x" : r;
        }

        static string NewId()
        {
            const string abc = "abcdefghjkmnpqrstuvwxyz23456789"; // without the look-alikes: the user may read it out
            var b = new byte[6];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            return new string(b.Select(x => abc[x % abc.Length]).ToArray());
        }

        // sends the archive; kind: "hardware" or "crash". Returns the report's id, shown to the user. Throws with the
        // reason in the interface's language when it could not be sent.
        public static string Send(byte[] zip, string kind)
        {
            string tk = Token();
            if (tk == null) throw new Exception(L.T("в этой сборке нет ключа отправки"));
            string id = NewId();
            var now = DateTime.UtcNow;
            string name = now.ToString("yyyyMMdd-HHmmss") + "_" + Safe(Hw.MachineType, 24) + "_" + Safe(Hw.Bios, 16) + "_" + Updater.Current + "_" + Safe(kind, 12) + "_" + id + ".rtr";
            string url = "https://api.github.com/repos/" + Repo + "/contents/reports/" + now.ToString("yyyy-MM") + "/" + name;
            var data = Encoding.UTF8.GetBytes("{\"message\":\"report " + name + "\",\"content\":\"" + Convert.ToBase64String(Encrypt(zip)) + "\"}");
            int code = 0;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    var rq = (HttpWebRequest)WebRequest.Create(url);
                    rq.Method = "PUT"; rq.UserAgent = "RedTune/" + Updater.Current; rq.Accept = "application/vnd.github+json";
                    rq.Headers["Authorization"] = "Bearer " + tk; rq.Headers["X-GitHub-Api-Version"] = "2022-11-28";
                    rq.ContentType = "application/json"; rq.Timeout = 60000; rq.ReadWriteTimeout = 60000; rq.ContentLength = data.Length;
                    using (var s = rq.GetRequestStream()) s.Write(data, 0, data.Length);
                    using (var rs = (HttpWebResponse)rq.GetResponse())
                    {
                        code = (int)rs.StatusCode;
                        if (code == 201 || code == 200) return id;
                    }
                }
                catch (WebException ex)
                {
                    var r = ex.Response as HttpWebResponse;
                    code = r != null ? (int)r.StatusCode : 0;
                    if (r != null) r.Close();
                    // 409: another report was being written at the same moment; 5xx or no answer: once more
                    if (code != 409 && code != 0 && code < 500) break;
                }
                if (attempt < 3) Thread.Sleep(1500 * attempt);
            }
            throw new Exception(code == 0 ? L.T("нет связи с GitHub")
                : code == 401 || code == 403 || code == 404 ? L.T("ключ отправки устарел, нужна новая версия Red Tune")
                : L.T("GitHub ответил ") + code);
        }
    }
}
