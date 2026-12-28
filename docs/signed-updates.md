# Signed updates

The viewer installs an update only when the project has signed it. The digests that GitHub gives come from the same place as the files, so they
show a download that went wrong, but not a file that somebody has replaced there.

## How it works

- The build (`.github/workflows/windows.yml`) writes `signed-files.txt` with `tools/sign-files.cs` and puts it into the release, next to the files. It names the version
  (or `test`), the commit, the time, and each file with its SHA-256 and size. The last line is the signature of all lines before it: ECDSA P-256 with SHA-256.
- The viewer (`SignedList` and `UpdateClient` in Core, `Updates`) reads that list first and checks it with the public key it carries. The list has to be of the version that was
  offered, and newer than the one that runs. Only then the file is downloaded, and compared with the digest in the list.
- Without the list, or with a wrong one, nothing is downloaded and the running version stays.

What it does not cover:

- **Who can change the workflows of this repository or read its secrets can sign too.** The account needs two-factor authentication.
- **The first download**, by hand from the page of the versions. Windows has its own signatures for that, with a paid certificate, which CutSight does not have.
- **The update to the first version that has this check**, which is still made by the version before it.
- **The `.deb`**, which the viewer does not install: it opens the page of the versions.

By hand, the list can be checked on Linux with the key from `SignedList.Keys` in a file `key.txt`:

```bash
base64 -d key.txt | openssl pkey -pubin -inform DER -out key.pem
head -n -1 signed-files.txt > text
tail -n 1 signed-files.txt | cut -d' ' -f2 | base64 -d > signature
openssl dgst -sha256 -verify key.pem -signature signature text
```

## The key

The private key is the secret `CUTSIGHT_UPDATE_KEY` of the repository (Settings → Secrets and variables → Actions). GitHub does not show it again, so the maintainer keeps a copy
outside the repository. It never goes into a file here, a log or a message. Without the secret a test build is published unsigned, with a warning in the run, and a version is not published at all.

GitHub reads the secrets when a run is queued: a run that was started before the secret was set, or changed, does not have it. The step "Signed list of the files" says how many files it has signed.

A branch from before the signature publishes a test build without the list, which a viewer with this check refuses. Merge `main` into the branch first.

A new key:

```bash
openssl ecparam -name prime256v1 -genkey -noout | openssl pkcs8 -topk8 -nocrypt -outform DER | base64 -w0 > private.txt
base64 -d private.txt | openssl pkey -inform DER -pubout -outform DER | base64 -w0   # the public one
```

To change it, add the new public key to `SignedList.Keys` next to the old one and release that version signed with the **old** key. Then put the new key into the secret. The old one is taken
out of the code when nobody updates from versions before that any more. If the key was stolen, take it out at once and tell people to download the new version by hand.
