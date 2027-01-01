$ErrorActionPreference = 'Stop'
$dll = Resolve-Path "$PSScriptRoot/../src/bin/Debug/net10.0-windows/Luma.dll"
$assembly = [Reflection.Assembly]::LoadFrom($dll.Path)
$lookup = $assembly.GetType('Luma.RatingLookup')
$item = [System.Text.Json.JsonSerializer]::Deserialize(
    '{"Type":"Series","Name":"示例","ProductionYear":2025,"Genres":["动画"]}',
    $assembly.GetType('Luma.Item'), [System.Text.Json.JsonSerializerOptions]::Default)
$rows = [System.Text.Json.Nodes.JsonNode]::Parse('[
    {"platform":"TV","name_cn":"示例","date":"2024-01-01","rating":{"score":9}},
    {"platform":"剧场版","name_cn":"示例","date":"2025-01-01","rating":{"score":8}},
    {"platform":"TV","name_cn":"示例","date":"2025-01-01","rating":{"score":7}}
]')
if ($lookup::Match($item,$rows,$false,@('示例'),$false).Value -ne 7) { throw 'Year or format mismatch' }
$rows.Add($rows[2].DeepClone())
if ($null -ne $lookup::Match($item,$rows,$false,@('示例'),$false)) { throw 'Ambiguous title' }
$mal = [System.Text.Json.Nodes.JsonNode]::Parse('[{"type":"TV","titles":[{"title":"Sample"}],"aired":{"from":"2025-03-01"},"score":7.5}]')
if ($lookup::Match($item,$mal,$true,@('Sample'),$false).Value -ne 7.5) { throw 'Alias mismatch' }
$data = [System.Text.Json.Nodes.JsonNode]::Parse('{"ratings":[
    {"source":"tomatoes","value":0},{"source":"popcorn","value":83},
    {"source":"imdb","value":7.2},{"source":"tomatoes","value":101}]}')
$scores = $lookup::ParseList($data)
if (($scores.Source -join ',') -ne 'rt,pop,imdb' -or $scores[0].Number -ne '0%' -or $scores[1].Number -ne '83%') { throw 'Rating source or scale mismatch' }
'Rating checks passed'
