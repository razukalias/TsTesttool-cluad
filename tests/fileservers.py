"""An SFTP server (2222), an FTP server (2121) and an FTPS server (2122) for FileServerStepTests: pip install asyncssh pyftpdlib pyOpenSSL; user u, password p;w.
Then run the tests with OTE_TEST_FILESERVERS=1."""
import asyncio, os, shutil, subprocess, threading
import asyncssh
from pyftpdlib.authorizers import DummyAuthorizer
from pyftpdlib.handlers import FTPHandler, TLS_FTPHandler
from pyftpdlib.servers import ThreadedFTPServer

ROOT = "/tmp/ote-fileservers"
shutil.rmtree(ROOT, ignore_errors=True)
for name in ("sftp", "ftp", "ftps"): os.makedirs(f"{ROOT}/{name}")
subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "30", "-subj", "/CN=test", "-keyout", f"{ROOT}/tls.pem", "-out", f"{ROOT}/tls.crt"], check=True, capture_output=True)
with open(f"{ROOT}/tls.pem", "a") as pem: pem.write(open(f"{ROOT}/tls.crt").read())
client = asyncssh.generate_private_key("ssh-ed25519"); client.write_private_key(f"{ROOT}/client_key"); client.write_public_key(f"{ROOT}/client_key.pub")

def ftp(folder, port, tls):
    users = DummyAuthorizer(); users.add_user("u", "p;w", f"{ROOT}/{folder}", perm="elradfmwMT")
    handler = type("H" + folder, (TLS_FTPHandler if tls else FTPHandler,), {"authorizer": users, "auth_failed_timeout": 0.1})
    if tls: handler.certfile = f"{ROOT}/tls.pem"; handler.tls_control_required = True; handler.tls_data_required = True
    ThreadedFTPServer(("127.0.0.1", port), handler).serve_forever()

class Ssh(asyncssh.SSHServer):
    def begin_auth(self, username): return True
    def password_auth_supported(self): return True
    def validate_password(self, username, password): return username == "u" and password == "p;w"

class Sftp(asyncssh.SFTPServer):
    def __init__(self, chan): super().__init__(chan, chroot=f"{ROOT}/sftp")

async def main():
    await asyncssh.create_server(Ssh, "127.0.0.1", 2222, server_host_keys=[asyncssh.generate_private_key("ssh-rsa")], authorized_client_keys=f"{ROOT}/client_key.pub", sftp_factory=Sftp)
    print("ready", flush=True)
    await asyncio.Event().wait()

threading.Thread(target=ftp, args=("ftp", 2121, False), daemon=True).start()
threading.Thread(target=ftp, args=("ftps", 2122, True), daemon=True).start()
asyncio.run(main())
