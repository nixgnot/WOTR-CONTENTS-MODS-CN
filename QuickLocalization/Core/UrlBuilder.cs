using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace QuickLocalization.Core
{
    /// <summary>
    /// 安全的 URL 路径分段转义与 SHA256 计算工具。
    /// </summary>
    public static class UrlBuilder
    {
        /// <summary>
        /// 将 baseUrl 与相对路径拼接，并对每个路径分段做 Uri.EscapeDataString，
        /// 确保空格（Nine Swords）、&amp;（Cowboys&amp;Demons）、括号及中文路径不被错误解析。
        /// </summary>
        public static string BuildRawUrl(string baseUrl, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                throw new ArgumentException("baseUrl cannot be null or empty.", nameof(baseUrl));
            }

            string cleanBase = baseUrl.Trim().TrimEnd('/');
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                return cleanBase;
            }

            var segments = relativePath
                .Replace('\\', '/')
                .Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(Uri.EscapeDataString);

            return cleanBase + "/" + string.Join("/", segments);
        }

        public static string ComputeSha256Hex(byte[] bytes)
        {
            if (bytes == null)
            {
                return string.Empty;
            }

            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(bytes);
            var sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
            {
                sb.Append(hash[i].ToString("x2"));
            }
            return sb.ToString();
        }

        public static string ComputeSha256Hex(string utf8Content)
        {
            if (utf8Content == null)
            {
                return string.Empty;
            }

            return ComputeSha256Hex(Encoding.UTF8.GetBytes(utf8Content));
        }

        public static string ComputeFileSha256Hex(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return string.Empty;
            }

            using var stream = File.OpenRead(filePath);
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(stream);
            var sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
            {
                sb.Append(hash[i].ToString("x2"));
            }
            return sb.ToString();
        }
    }
}
