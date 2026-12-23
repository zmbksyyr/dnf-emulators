# Windows PowerShell 5.1. Run on a fresh, complete copy; never rewrite the editable UI.
[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$WebRoot)
$ErrorActionPreference='Stop'
$WebRoot=(Resolve-Path -LiteralPath $WebRoot).Path.TrimEnd('\','/')
if($WebRoot -eq [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\Server\GmWeb'))){ throw 'Use a staging copy, not Server\GmWeb.' }
$index=Join-Path $WebRoot 'index.html'
$utf8=[Text.UTF8Encoding]::new($false,$true)
$html=[IO.File]::ReadAllText($index,$utf8)
if($html.Contains('gm-bundle-')){ throw 'Already packed. Copy fresh assets first.' }

# Only ordinary local classic scripts and stylesheets from our template. Preserve other
# tags and split at markup, mode changes and strict/sloppy boundaries. Same-directory
# CSS output preserves relative url() and data URIs without parsing/re-escaping them.
$pattern='<link rel="stylesheet" href="(?<css>(?:css/)?[\w-]+\.css)(?:\?[^"]*)?">|<script (?<late>defer )?src="(?<js>js/[\w-]+\.js)(?:\?[^"]*)?"></script>'
$assets=[regex]::Matches($html,$pattern)
$groups=[Collections.Generic.List[object]]::new()
$previous=-1
$group=$null
foreach($asset in $assets){
    $css=$asset.Groups['css'].Success
    $path=$asset.Groups['css'].Value+$asset.Groups['js'].Value
    $source=[IO.File]::ReadAllText((Join-Path $WebRoot $path),$utf8)
    $late=$asset.Groups['late'].Value
    if($css){
        $source=$source -replace '^\s*@charset\s+"utf-8";',''
        if($source -match '@(import|charset|namespace)\b'){ $group=$null; continue }
        $key='css:'+([IO.Path]::GetDirectoryName($path))
    } else {
        if($path -eq 'js/uuid-compat.js' -or $source -match 'document\.currentScript'){ $group=$null; continue }
        $strict=$source -cmatch '^(?:\s|//[^\n]*\n|/\*[\s\S]*?\*/)*["'']use strict["'']'
        $key='js:'+$late+$strict
    }
    if(!$group -or $group.key -ne $key -or $html.Substring($previous,$asset.Index-$previous).Trim().Length){
        $group=@{key=$key;css=$css;late=$late;first=$asset.Index;folder=[IO.Path]::GetDirectoryName($path);
            files=[Collections.Generic.List[string]]::new()}
        $groups.Add($group)
    }
    $previous=$asset.Index+$asset.Length
    $group.end=$previous
    $group.files.Add($source)
}
$sha=[Security.Cryptography.SHA256]::Create()
$tmp=$index+'.'+[Guid]::NewGuid().ToString('N')+'.tmp'
try {
    $saved=0
    # Replace from the end so the original offsets stay valid. No IIFE wrapping:
    # top-level declarations intentionally share the page's global environment.
    $groups.Reverse()
    foreach($g in $groups){
        if($g.files.Count -lt 2){ continue }
        if($g.css){
            $body='@charset "UTF-8";'+[Environment]::NewLine+($g.files -join [Environment]::NewLine)
            $ext='.css'
        } else {
            $body=$g.files -join ([Environment]::NewLine+';'+[Environment]::NewLine)
            $ext='.js'
        }
        $hash=[BitConverter]::ToString($sha.ComputeHash($utf8.GetBytes($body))).Replace('-','').Substring(0,16).ToLowerInvariant()
        $url=[IO.Path]::Combine($g.folder,('gm-bundle-'+$hash+$ext)).Replace('\','/')
        [IO.File]::WriteAllText((Join-Path $WebRoot $url),$body,$utf8)
        if($g.css){ $tag='<link rel="stylesheet" href="'+$url+'">' }
        else { $tag='<script '+$g.late+'src="'+$url+'"></script>' }
        $html=$html.Remove($g.first,$g.end-$g.first).Insert($g.first,$tag)
        $saved+=$g.files.Count-1
    }
    if($saved -gt 0){
        [IO.File]::WriteAllText($tmp,$html,$utf8)
        [IO.File]::Replace($tmp,$index,[NullString]::Value)
    }
    Write-Host ('GM Web: '+$assets.Count+' assets -> '+($assets.Count-$saved)+' requests.')
} finally {
    $sha.Dispose()
    if([IO.File]::Exists($tmp)){ [IO.File]::Delete($tmp) }
}
