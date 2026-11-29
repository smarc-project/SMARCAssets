using System.Runtime.CompilerServices;

// The EditMode tests build frames with AsciiBytes and the NM3 framing helpers, which are internal.
[assembly: InternalsVisibleTo("SMARC.SMARCAssets.Tests.Editor")]
