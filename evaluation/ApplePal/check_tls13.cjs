// Exercise the unmodified PortableTLS SslStream client against a separate
// TLS 1.3 implementation. TLS records travel over pipes, with no TCP listener.
const { spawn } = require('node:child_process')
const { readFileSync } = require('node:fs')
const { resolve } = require('node:path')
const { Duplex } = require('node:stream')
const { createSecureContext, TLSSocket } = require('node:tls')

const [fixtures, command, ...prefix] = process.argv.slice(2)
const provider = process.env.WIND_TEST_TLS || 'stock'
if (!['stock', 'portable'].includes(provider)) throw new Error('Invalid provider')
if (!fixtures || !command)
    throw new Error('Usage: node check_tls13.cjs <fixtures> <Probe command> [args...]')

const reasons = {
    name: /RemoteCertificateNameMismatch/,
    root: /PartialChain|UntrustedRoot/,
    expired: /NotTimeValid/,
    eku: /NotValidForUsage/,
}

function rejected(scenario, diagnostic) {
    if (provider === 'stock') return reasons[scenario].test(diagnostic)
    const flags = /certificate flags (\d+)/.exec(diagnostic)
    const bit = { name: 4, root: 8, expired: 1, eku: 4096 }[scenario]
    return flags && (Number(flags[1]) & bit) !== 0
}

function pem(file, type) {
    const data = readFileSync(resolve(fixtures, file)).toString('base64').match(/.{1,64}/g)
    return ['-----BEGIN ' + type + '-----', ...data, '-----END ' + type + '-----', ''].join('\n')
}

async function exchange(key, mode, scenario) {
    const certName = scenario === 'expired' ? 'expired' : scenario === 'eku' ? 'client-only' : key + '-direct'
    const secureContext = createSecureContext({
        minVersion: 'TLSv1.3', maxVersion: 'TLSv1.3',
        key: pem(key + '.pk8', 'PRIVATE KEY'),
        cert: pem(certName + '.der', 'CERTIFICATE'),
    })
    const child = spawn(command, [...prefix, resolve(fixtures), provider, 'client', key, '13', scenario, mode], {
        env: {
            ...process.env,
            DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK: provider === 'stock' ? '1' : undefined,
            SIMCTL_CHILD_DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK: provider === 'stock' ? '1' : undefined,
        },
    })
    const done = new Promise((ok, fail) => {
        child.once('error', fail)
        child.once('close', ok)
    })
    const transport = Duplex.from({ writable: child.stdin, readable: child.stdout })
    const server = new TLSSocket(transport, { isServer: true, secureContext })
    const chunks = []
    let error = '', diagnostic = '', sni
    child.stderr.on('data', chunk => { diagnostic += chunk })
    server.on('secure', () => { sni = server.servername })
    server.on('data', chunk => {
        chunks.push(chunk)
        server.write(chunk)
    })
    server.on('end', () => server.end())
    server.on('error', cause => { error = cause.message })
    const timer = setTimeout(() => {
        child.kill()
        server.destroy()
    }, 15000)
    try {
        const code = await done
        const data = Buffer.concat(chunks)
        const ok = scenario === 'ok'
            ? !error && sni === 'server.example.test' && data.length === 35119 &&
              diagnostic.includes('PASS negotiated TLS 13') && diagnostic.includes('PASS complete payload') &&
              diagnostic.includes('PASS close_notify') && diagnostic.includes('PASS shutdown')
            : data.length === 0 && diagnostic.includes('PASS certificate rejected ' + scenario) &&
              rejected(scenario, diagnostic)
        const label = [key, 'TLS1.3', scenario, mode].join(' ')
        if (code !== 0 || !ok || diagnostic.includes('dn2cpp: async: deadlock'))
            throw new Error(`${label} client=${code} sni=${sni} bytes=${data.length}\n${error}\n${diagnostic}`)
        console.log('PASS ' + label)
    } finally {
        clearTimeout(timer)
        server.destroy()
    }
}

async function main() {
    for (const key of ['rsa', 'ec'])
        for (const mode of ['sync', 'async'])
            for (const scenario of ['ok', 'name', 'root', 'expired', 'eku']) {
                if (key === 'ec' && (scenario === 'expired' || scenario === 'eku')) continue
                await exchange(key, mode, scenario)
            }
}

main().catch(error => {
    console.error(error)
    process.exitCode = 1
})
