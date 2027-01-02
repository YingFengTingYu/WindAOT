// One loopback client process per trust policy. Compare curl's own CA
// selection with SocketsHttpHandler's X509ChainPolicy and ALPN behavior.
const { execFile, execFileSync } = require('node:child_process')
const { mkdtempSync, readFileSync, rmSync, writeFileSync } = require('node:fs')
const https = require('node:https')
const http2 = require('node:http2')
const { tmpdir } = require('node:os')
const { join, resolve } = require('node:path')
const { promisify } = require('node:util')
const { once } = require('node:events')

const [generator, client, flag] = process.argv.slice(2)
const modes = ['--http2', '--framework-system', '--framework-mbedtls']
if (!generator || !client || process.argv.length > 5 || (flag !== undefined && !modes.includes(flag)))
    throw new Error('Expected Fixtures.dll, client executable and optionally ' + modes.join(' or '))
const framework = flag?.startsWith('--framework-')
const mbed = flag === '--framework-mbedtls'
const h2 = framework || flag === '--http2'
const payload = Buffer.alloc(98317)
for (let i = 0; i < payload.length; ++i) payload[i] = (i * 31 + 17) & 255

function pem(file, label) {
    const data = readFileSync(file).toString('base64').match(/.{1,64}/g)
    return ['-----BEGIN ' + label + '-----', ...data, '-----END ' + label + '-----', ''].join('\n')
}

function rejected(scenario, output) {
    if (!framework) return /^REJECT .*certificat/i.test(output)
    if (mbed) return output.startsWith('REJECT PlatformNotSupportedException Mbed TLS SslStream does not support ALPN')
    const reason = {
        default: /PartialChain|UntrustedRoot/,
        root: /PartialChain|UntrustedRoot/,
        name: /RemoteCertificateNameMismatch/,
        expired: /NotTimeValid/,
        'client-only': /NotValidForUsage/,
    }[scenario]
    return output.startsWith('REJECT AuthenticationException ') && reason.test(output)
}

async function exchange(dir, version, scenario) {
    const plain = version === 'h2c'
    const key = scenario === 'ec' ? 'ec' : 'rsa'
    const cert = scenario === 'expired' || scenario === 'client-only' ? scenario : key
    const success = plain || (!mbed && (scenario === 'rsa' || scenario === 'ec'))
    const requests = []
    let connections = 0, handshakes = 0
    const sockets = new Set()
    const server = plain ? http2.createServer() : (h2 ? http2.createSecureServer : https.createServer)({
        minVersion: version, maxVersion: version,
        cert: pem(join(dir, cert + '.der'), 'CERTIFICATE') +
            (cert === key ? pem(join(dir, 'issuer.der'), 'CERTIFICATE') : ''),
        key: pem(join(dir, key + '.pk8'), 'PRIVATE KEY'),
    })
    server.on('secureConnection', () => handshakes++)
    server.on('request', (req, res) => {
        const request = [req.method, req.url, req.httpVersion]
        if (!plain) request.push(req.socket.getProtocol(), req.socket.servername)
        requests.push(request)
        if (h2) {
            if (!plain) request.push(req.socket.alpnProtocol)
            if (framework) request.push(req.headers[':authority'])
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
        delete env.DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK
        const port = String(server.address().port)
        const root = scenario === 'root' ? 'other' : 'root'
        let args
        if (framework) {
            // Only the system TLS 1.3 client opts into Network.framework.
            if (!mbed && version === 'TLSv1.3') env.DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK = '1'
            const anchor = plain || scenario === 'default' ? '-' : join(dir, root + '.der')
            args = [plain ? 'plain' : scenario === 'name' ? 'name' : 'tls', port, anchor]
        } else {
            if (scenario !== 'default') env.DN2CPP_HTTP_CAINFO = join(dir, root + '.pem')
            args = [h2 ? '--verify-h2' : '--verify-https', scenario === 'name' ? '127.0.0.1' : 'localhost', port]
        }
        const result = await promisify(execFile)(resolve(client), args, { env, timeout: 20000 })
            .catch(error => {
                if (error.code !== 3) throw error
                return error
            })
        const output = result.stdout.trim()
        if (env.DN2CPP_GC_STATS === '1' && ['0', '1'].includes(env.DN2CPP_GC_INCREMENTAL)) {
            const collector = env.DN2CPP_GC_INCREMENTAL === '1' ? 'incremental' : 'stop-the-world'
            if (!result.stderr.includes('GC mode: ' + collector))
                throw new Error('Expected native GC mode ' + collector)
        }
        const expected = plain ? ['POST', '/verified', '2.0', 'localhost', true]
            : h2 ? ['POST', '/verified', '2.0', version, 'localhost', 'h2', ...(framework ? ['localhost'] : []), true]
            : ['GET', '/verified', '1.1', version, 'localhost']
        const ok = success
            ? result.code === undefined && output === (h2 ? 'PASS verified HTTP/2' : 'PASS verified HTTPS') &&
                JSON.stringify(requests) === JSON.stringify([expected])
            : result.code === 3 && rejected(scenario, output) && requests.length === 0 && (!mbed || handshakes === 0)
        if (!ok || connections !== 1)
            throw new Error(JSON.stringify({ version, scenario, connections, handshakes, requests, output }))
        console.log('PASS', h2 ? 'h2' : 'http/1.1', version, scenario, 'requests=' + requests.length)
    } finally {
        server.close()
        for (const socket of sockets) socket.destroy()
    }
}

async function main() {
    const temp = mkdtempSync(join(tmpdir(), 'wind-apple-http-'))
    const dir = join(temp, 'fixtures')
    try {
        execFileSync('dotnet', [resolve(generator), dir, '--localhost'])
        if (framework) {
            await exchange(dir, 'h2c', 'plain')
        } else {
            for (const name of ['root', 'other'])
                writeFileSync(join(dir, name + '.pem'), pem(join(dir, name + '.der'), 'CERTIFICATE'))
        }
        const cases = mbed ? ['rsa'] : ['rsa', 'ec', 'default', 'root', 'name', 'expired', 'client-only']
        for (const version of ['TLSv1.2', 'TLSv1.3'])
            for (const scenario of cases) await exchange(dir, version, scenario)
    } finally {
        rmSync(temp, { recursive: true })
    }
}

main().catch(error => { console.error(error); process.exitCode = 1 })
