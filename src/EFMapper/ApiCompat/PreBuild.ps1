param([string]$version)
echo $version
$versionNumbers = $version.Split(".")
if($versionNumbers[1] -eq "0" -AND $versionNumbers[2] -eq "0")
{
    $oldVersion = $versionNumbers[0] - 1
}else{
    $oldVersion = $versionNumbers[0]
}
$oldVersion = $oldVersion.ToString() +".0.0"
echo $oldVersion
& ..\..\nuget install EFMapper -Version $oldVersion -OutputDirectory ..\LastMajorVersionBinary
& copy ..\LastMajorVersionBinary\EFMapper.$oldVersion\lib\net*.0\EFMapper.dll ..\LastMajorVersionBinary
