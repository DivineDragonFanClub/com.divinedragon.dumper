using System;
using System.Net;

namespace DivineDragon
{
    /// <summary>A failed call to AssetRipper's HTTP API.</summary>
    public class AssetRipperApiException : Exception
    {
        public HttpStatusCode ErrorCode { get; set; }

        public AssetRipperApiException(HttpStatusCode errorCode, string message) : base(message)
        {
            ErrorCode = errorCode;
        }
    }
}
