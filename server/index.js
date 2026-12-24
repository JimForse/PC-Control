// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 JimForse
'use strict';
/*
 * MCP server (stdio) for Claude Desktop on Windows.
 *
 * PcControl.cs does the work. Windows PowerShell, which is part of every Windows 10 and 11,
 * compiles and runs it. The program goes there through a pipe and not as a file, because
 * depending on the Windows version PowerShell cannot see the folder where Claude keeps extensions.
 */
const { spawn } = require('child_process');
const fs = require('fs');
const path = require('path');
const readline = require('readline');
const { version } = require('../manifest.json');
const { instructions, tools } = require('./tools.json');

const WINDOWS = process.env.SystemRoot || 'C:\\Windows';
process.env.windir = WINDOWS; // Claude Desktop does not pass it on
const POWERSHELL = path.join(WINDOWS, 'System32', 'WindowsPowerShell', 'v1.0', 'powershell.exe');
const START = `
$ErrorActionPreference = 'Stop'
if ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage') {
  @{ fatal = 'a security policy of Windows limits PowerShell on this computer' } | ConvertTo-Json -Compress
  exit
}
$utf8 = New-Object Text.UTF8Encoding $false
$reader = New-Object IO.StreamReader ([Console]::OpenStandardInput()), $utf8
$writer = New-Object IO.StreamWriter ([Console]::OpenStandardOutput()), $utf8
try {
  # The compiler fails when this path has letters that the code page of the system lacks
  if ($env:TEMP -match '[^ -~]') {
    $env:TEMP = $env:TMP = (New-Object -ComObject Scripting.FileSystemObject).GetFolder($env:TEMP).ShortPath
  }
  $source = ($reader.ReadLine() | ConvertFrom-Json).source
  Add-Type -TypeDefinition $source -IgnoreWarnings -ReferencedAssemblies System.Drawing, System.Windows.Forms, System.Web.Extensions
  [PcControl.Helper]::Run($reader, $writer)
} catch {
  $writer.WriteLine((@{ fatal = [string]$_ } | ConvertTo-Json -Compress))
  $writer.Flush()
}`;

let helper = null;          // the running PowerShell, started by the first tool call
const active = new Map();   // MCP request id -> number of the request to the helper

function startHelper() {
  const child = spawn(POWERSHELL,
    // InputFormat None: PowerShell must leave the input to our program.
    ['-NoLogo', '-NoProfile', '-NonInteractive', '-STA',
      '-InputFormat', 'None', '-OutputFormat', 'Text', '-Command', START],
    { windowsHide: true });
  const started = { child, waiting: new Map(), count: 0 };
  let trouble = '';

  function stopped(reason) {
    if (helper === started) helper = null;
    for (const answer of started.waiting.values()) {
      answer({
        content: [{ type: 'text', text: `The Windows part of PC Control stopped: ${reason}` }],
        isError: true,
      });
    }
    started.waiting.clear();
  }

  child.on('error', (e) => stopped(e.code === 'ENOENT'
    ? 'Windows PowerShell 5.1 is missing. The user can add it in the optional features of Windows.'
    : e.message));
  child.on('close', (code) => stopped(trouble.trim() || `exit code ${code}`));
  child.stdin.on('error', () => {}); // 'close' reports it
  child.stderr.on('data', (data) => {
    trouble = (trouble + data).slice(-2000);
    process.stderr.write(data);
  });
  readline.createInterface({ input: child.stdout }).on('line', (line) => {
    let message;
    try {
      message = JSON.parse(line);
    } catch {
      return;
    }
    if (message.fatal) {
      trouble = message.fatal;
      console.error(message.fatal);
      return;
    }
    const answer = started.waiting.get(message.id);
    started.waiting.delete(message.id);
    if (answer) answer({ content: message.content, isError: message.isError });
  });

  const source = fs.readFileSync(path.join(__dirname, 'PcControl.cs'), 'utf8');
  child.stdin.write(JSON.stringify({ source }) + '\n');
  return started;
}

function callTool(id, params) {
  return new Promise((resolve) => {
    helper = helper || startHelper();
    const number = ++helper.count;
    active.set(id, number);
    helper.waiting.set(number, (result) => {
      active.delete(id);
      resolve(result);
    });
    helper.child.stdin.write(
      JSON.stringify({ id: number, tool: params.name, args: params.arguments || {} }) + '\n');
  });
}

async function handle({ id, method, params = {} }) {
  switch (method) {
    case 'initialize':
      return {
        protocolVersion: params.protocolVersion || '2025-06-18',
        capabilities: { tools: {} },
        serverInfo: { name: 'pc-control-windows', version },
        instructions,
      };
    case 'ping':
      return {};
    case 'tools/list':
      return { tools };
    case 'tools/call':
      return callTool(id, params);
    default:
      return null;
  }
}

readline.createInterface({ input: process.stdin }).on('line', async (line) => {
  let message;
  try {
    message = JSON.parse(line);
  } catch {
    return;
  }
  if (message.method === 'notifications/cancelled') {
    const number = active.get((message.params || {}).requestId);
    if (number && helper) helper.child.stdin.write(JSON.stringify({ cancel: number }) + '\n');
  }
  if (message.id === undefined || !message.method) return;
  let reply;
  try {
    const result = await handle(message);
    reply = result ? { result } : { error: { code: -32601, message: 'Method not found' } };
  } catch (e) { // Windows may forbid to start PowerShell
    reply = { error: { code: -32603, message: e.message } };
  }
  process.stdout.write(JSON.stringify({ jsonrpc: '2.0', id: message.id, ...reply }) + '\n');
}).on('close', () => process.exit(0)); // the helper notices that its input ended
