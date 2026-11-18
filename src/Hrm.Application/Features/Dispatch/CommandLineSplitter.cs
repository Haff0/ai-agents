using System.Text;

namespace Hrm.Application.Features.Dispatch;

/// <summary>
/// Tách một dòng lệnh cấu hình (vd. <c>dotnet test --filter "Category!=Integration"</c>) thành argv. Không qua shell:
/// không có biến, pipe hay chuyển hướng; chỉ khoảng trắng và dấu nháy kép/đơn.
/// </summary>
public static class CommandLineSplitter
{
    public static IReadOnlyList<string> Split(string? commandLine)
    {
        var args = new List<string>();
        if (string.IsNullOrWhiteSpace(commandLine))
            return args;

        var tokenizer = new Tokenizer(args);
        foreach (var c in commandLine)
            tokenizer.Feed(c);
        tokenizer.Finish();
        return args;
    }

    private sealed class Tokenizer(List<string> args)
    {
        private readonly StringBuilder _current = new();
        private bool _inToken;
        private char _quote = '\0';

        public void Feed(char c)
        {
            if (_quote != '\0')
                FeedQuoted(c);
            else if (c is '"' or '\'')
            {
                _quote = c;
                _inToken = true;
            }
            else if (char.IsWhiteSpace(c))
                EndToken();
            else
            {
                _current.Append(c);
                _inToken = true;
            }
        }

        public void Finish()
        {
            if (_inToken)
                args.Add(_current.ToString());
        }

        private void FeedQuoted(char c)
        {
            if (c == _quote)
                _quote = '\0';
            else
                _current.Append(c);
        }

        private void EndToken()
        {
            if (!_inToken)
                return;
            args.Add(_current.ToString());
            _current.Clear();
            _inToken = false;
        }
    }
}
