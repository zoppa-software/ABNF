using System.Text;
using Abnf;

var rule = AbnfParser.Parse("""
	word = 1*3(ALPHA / DIGIT) ["-"] / "?"
	""").Single();
Console.WriteLine(rule);

var commandRule = """
arguments  = *(option NUL) operand *(NUL operand)

option     = verbose / output
verbose    = %s"-v" / %s"--verbose"
output     = (%s"-o" / %s"--output") NUL filename

operand    = operand-first *arg-byte
filename   = 1*arg-byte

operand-first = %x01-2C / %x2E-FF
arg-byte      = %x01-FF
NUL           = %x00
""";
var tokens = new[] { "--verbose", "--output", "out file.txt", "input.txt" };

var parsed = AbnfCommandParser.Parse(commandRule, "arguments", tokens);
Console.WriteLine(parsed);