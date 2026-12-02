using System.Runtime.CompilerServices;

// EditMode tests call the covariance fill on GT_Odom_Pub, which is internal.
[assembly: InternalsVisibleTo("SMARC.SMARCAssets.Tests.Editor")]
[assembly: InternalsVisibleTo("SMARC.SMARCAssets.Tests.PlayMode")]
