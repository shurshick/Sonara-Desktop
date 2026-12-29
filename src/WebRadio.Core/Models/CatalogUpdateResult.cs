using System;

namespace WebRadio.Core.Models
{
    public sealed class CatalogUpdateResult
    {
        public int Added { get; set; }
        public int Updated { get; set; }
        public int Skipped { get; set; }
        public DateTime UpdatedAtUtc { get; set; }
    }
}
