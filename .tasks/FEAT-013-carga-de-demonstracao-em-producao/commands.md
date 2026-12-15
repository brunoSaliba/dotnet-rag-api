# FEAT-013: comandos da carga (operador)

São executados pelo operador, no Windows PowerShell 5.1, a partir da raiz do repositório, **só depois do Production Gate**. Cada bloco é colado separadamente e a saída é conferida antes do próximo. A chave nunca aparece em argumento de processo (I39): o `HttpClient` roda no próprio processo do PowerShell.

**Não inspecione `$r`, `$client` nem `$r.RequestMessage`:** a requisição guarda o cabeçalho `X-API-Key`, e o console o mostraria. Use só o que o `Show-Reply` imprime.

**Cole a chave só dentro do prompt do `Read-Host`.** Se possível, use o autotype do gerenciador de senhas; se colar, limpe depois a área de transferência, inclusive o histórico do Win+V. Se a chave cair fora do prompt, ela vai para o histórico do PSReadLine: apague a linha de `(Get-PSReadLineOption).HistorySavePath` e rotacione a chave.

## 0. Exportar os PDFs (local)

```powershell
$Dir = Join-Path $env:TEMP 'rag-demo'
dotnet run -c Release --project eval/RagApi.Evaluation -- --export-pdfs $Dir
Get-FileHash "$Dir\*.pdf" -Algorithm SHA256 | ForEach-Object { "{0}  {1}" -f $_.Hash.Substring(0,12), (Split-Path $_.Path -Leaf) }
```

Hashes esperados: os mesmos da evidência do AC1, se a máquina e a fonte forem as mesmas.
- `3404E3EB388A`: contrato-suporte-nimbus
- `1DEECBD2F9DF`: manual-sensor-hidra
- `5BDBD61BE97E`: politica-rh-aurora

## 1. Ler a chave e criar o cliente

A linha do `Read-Host` vai sozinha.

```powershell
$sec = Read-Host 'Chave de API' -AsSecureString
```

```powershell
Add-Type -AssemblyName System.Net.Http
$Base = 'https://rag.bneli.tech'
$client = [System.Net.Http.HttpClient]::new()
$client.Timeout = [TimeSpan]::FromSeconds(120)
$client.DefaultRequestHeaders.Add('X-API-Key', [System.Net.NetworkCredential]::new('', $sec).Password)
function Show-Reply($r) { "{0} {1}" -f [int]$r.StatusCode, $r.Content.ReadAsStringAsync().GetAwaiter().GetResult() }
Show-Reply $client.GetAsync("$Base/documents").GetAwaiter().GetResult()
```

Esperado: `200` com a lista vazia. **Se a lista não vier vazia, pare** e cole a saída.

## 2. Enviar os 3 PDFs, um de cada vez, sem retry

```powershell
foreach ($name in 'politica-rh-aurora.pdf','contrato-suporte-nimbus.pdf','manual-sensor-hidra.pdf') {
  $r = $null
  $form = [System.Net.Http.MultipartFormDataContent]::new()
  $file = [System.Net.Http.ByteArrayContent]::new([IO.File]::ReadAllBytes((Join-Path $Dir $name)))
  $file.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::new('application/pdf')
  $form.Add($file, 'file', $name)
  try { $r = $client.PostAsync("$Base/documents", $form).GetAwaiter().GetResult() }
  catch { "$name -> erro de rede/timeout: $($_.Exception.GetBaseException().Message)"; 'Pare e cole a saída.'; break }
  finally { $form.Dispose() }
  "$name -> $(Show-Reply $r)"
  if (-not $r.IsSuccessStatusCode) { 'Falhou: pare e cole a saída.'; break }
}
```

Esperado: três `201`, cada um com o `id`. **Guarde os `id`**: eles são o rollback.
- **429, 504 ou erro de rede:** rode o passo 3 primeiro, porque o upload pode ter sido gravado mesmo com erro. Depois espere 1 minuto e reenvie só o que falta, uma vez.
- **409:** o documento já está lá; não reenvie.

## 3. Conferir o corpus (AC2, I38)

```powershell
Show-Reply $client.GetAsync("$Base/documents").GetAwaiter().GetResult()
```

Esperado: exatamente os 3 nomes, com `pageCount` 5, 6 e 6.

## 4. Perguntas (AC3)

```powershell
foreach ($q in 'Quantos dias de férias o colaborador da Aurora tem por ano?','Qual o valor do vale-refeição mensal da Aurora?') {
  $body = [System.Net.Http.StringContent]::new((@{ question = $q } | ConvertTo-Json -Compress), [Text.Encoding]::UTF8, 'application/json')
  Show-Reply $client.PostAsync("$Base/ask", $body).GetAwaiter().GetResult()
}
```

Esperado:
- `rh-01`: `answered:true`, com fonte em `politica-rh-aurora.pdf`, página 1;
- `un-01`: `answered:false`.

## 5. Encerrar (sempre, inclusive após falha)

```powershell
$client.Dispose(); Remove-Variable sec, client, r, form, file, body -ErrorAction SilentlyContinue
```

Depois **feche a janela do PowerShell**, o que descarta da memória a string da chave em claro.

## Rollback (só se necessário)

Para cada `id` guardado no passo 2:

```powershell
Show-Reply $client.DeleteAsync("$Base/documents/<id>").GetAwaiter().GetResult()
```

Esperado: `204`. Rode isso antes do passo 5, enquanto o cliente ainda existe; se a janela já foi fechada, refaça o passo 1. O `DELETE` apaga só os documentos da própria demo e está coberto pelo Production Gate (rollback do plano).
