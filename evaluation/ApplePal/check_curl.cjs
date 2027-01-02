// Loopback only. Use a fresh client process for each CA selection because
// WindAOT's curl transport reads DN2CPP_HTTP_CAINFO once per process.
const { execFile, execFileSync } = require('node:child_process')
const { mkdtempSync, readFileSync, rmSync, writeFileSync } = require('node:fs')
const { createServer } = require('node:https')
const { createSecureServer } = require('node:http2')
const { tmpdir } = require('node:os')
const { join, resolve } = require('node:path')
const { promisify } = require('node:util')
const { once } = require('node:events')

const [generator, client, flag] = process.argv.slice(2)
if (!generator || !client || (flag && flag !== '--http2'))
    throw new Error('Expected Fixtures.dll and the exported Http executable, optionally --http2')
const h2 = flag === '--http2'
const payload = Buffer.alloc(98317)
for (let i = 0; i < payload.length; ++i) payload[i] = (i * 31 + 17) & 255

function pem(file, label) {
    const data = readFileSync(file).toString('base64').match(/.{1,64}/g)
    return ['-----BEGIN ' + label + '-----', ...data, '-----END ' + label + '-----', ''].join('\n')
}

async function exchange(dir, version, scenario) {
    const key = scenario === 'ec' ? 'ec' : 'rsa'
    const cert = scenario === 'expired' || scenario === 'client-only' ? scenario : key
    const success = scenario === 'rsa' || scenario === 'ec'
    const host = scenario === 'name' ? '127.0.0.1' : 'localhost'
    const chain = pem(join(dir, cert + '.der'), 'CERTIFICATE') +
        (cert === key ? pem(join(dir, 'issuer.der'), 'CERTIFICATE') : '')
    const requests = []
    let connections = 0
    const sockets = new Set()
    const server = (h2 ? createSecureServer : createServer)({
        minVersion: version, maxVersion: version, cert: chain,
        key: pem(join(dir, key + '.pk8'), 'PRIVATE KEY'),
    }, (req, res) => {
        const request = [req.socket.getProtocol(), req.socket.servername, req.method, req.url, req.httpVersion]
        requests.push(request)
        if (h2) {
            request.push(req.socket.alpnProtocol)
            const chunks = []
            req.on('data', chunk => chunks.push(chunk))
            req.on('end', () => {
                const bytes = Buffer.concat(chunks)
                request.push(bytes.equals(payload))
                res.writeHead(200, { 'Content-Length': bytes.length })
                res.end(bytes.reverse())
            })
            return
        }
        res.writeHead(200, { 'Content-Length': 8, Connection: 'close' })
        res.end('verified')
    })
    server.on('connection', socket => {
        connections++
        sockets.add(socket)
        socket.on('close', () => sockets.delete(socket))
        socket.setTimeout(15000, () => socket.destroy())
    })
    server.listen(0, '127.0.0.1')
    await once(server, 'listening')
    try {
        const env = { ...process.env, NO_PROXY: '*', no_proxy: '*' }
        delete env.DN2CPP_HTTP_CAINFO
        if (scenario !== 'default')
            env.DN2CPP_HTTP_CAINFO = join(dir, scenario === 'root' ? 'other.pem' : 'root.pem')
        const result = await promisify(execFile)(resolve(client),
            [h2 ? '--verify-h2' : '--verify-https', host, String(server.address().port)], { env, timeout: 20000 })
            .catch(error => {
                if (error.code !== 3) throw error
                return error
            })
        const output = result.stdout.trim()
        const expected = h2 ? [version, 'localhost', 'POST', '/verified', '2.0', 'h2', true]
            : [version, 'localhost', 'GET', '/verified', '1.1']
        const ok = success
            ? output === (h2 ? 'PASS verified HTTP/2' : 'PASS verified HTTPS') &&
                JSON.stringify(requests) === JSON.stringify([expected])
            : result.code === 3 && /^REJECT .*certificat/i.test(output) && requests.length === 0
        if (!ok || connections !== 1)
            throw new Error(JSON.stringify({ version, scenario, connections, requests, output }))
        console.log('PASS', h2 ? 'h2' : 'http/1.1', version, scenario, 'requests=' + requests.length)
    } finally {
        server.close()
        for (const socket of sockets) socket.destroy()
    }
}

async function main() {
    const temp = mkdtempSync(join(tmpdir(), 'wind-apple-curl-'))
    const dir = join(temp, 'fixtures')
    try {
        execFileSync('dotnet', [resolve(generator), dir, '--localhost'])
        for (const name of ['root', 'other'])
            writeFileSync(join(dir, name + '.pem'), pem(join(dir, name + '.der'), 'CERTIFICATE'))
        for (const version of ['TLSv1.2', 'TLSv1.3'])
            for (const scenario of ['rsa', 'ec', 'default', 'root', 'name', 'expired', 'client-only'])
                await exchange(dir, version, scenario)
    } finally {
        rmSync(temp, { recursive: true })
    }
}

main().catch(error => { console.error(error); process.exitCode = 1 })
