using System.Collections.Generic;

namespace TimeGuard.Common;

public sealed class RulesDocument
{
    public List<ProcessRule> Rules { get; set; } = new();
}
