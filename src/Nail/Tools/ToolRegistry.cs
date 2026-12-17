using System;
using System.Collections.Generic;
using System.Linq;

namespace Nail.Tools
{
    public sealed class ToolRegistry
    {
        private readonly List<ITool> _tools = new List<ITool>();

        public IReadOnlyList<ITool> Tools => _tools;

        public void Register(ITool tool)
        {
            if (tool == null)
            {
                throw new ArgumentNullException(nameof(tool));
            }

            if (_tools.Any(t => string.Equals(t.Id, tool.Id, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("工具 ID 重复：" + tool.Id);
            }

            _tools.Add(tool);
        }
    }
}
