# Run maintenance requests from the panel in a separate Python process. Keep raw tool output private and
# report structured progress and recovery information.

"""Ruun maintenance worker. Only scan is read-only. Never echo subprocess output."""
import concurrent.futures, datetime, hashlib, io, json, os, re, shutil, subprocess, sys, tarfile, time
from pathlib import Path
from urllib.request import Request, urlopen
from urllib.error import HTTPError

class Problem(Exception): pass

# Raise an error if a condition is not met with a specified message.
def require(test, message):
    if not test: raise Problem(message)

# Print data as JSON to standard output with immediate flush.
def emit(**data):
    print(json.dumps(data), flush=True)

# Emit a progress message as a JSON object.
def step(message):
    emit(Progress=message)

# Run a command and return output or raise an error on failure.
def run(*args, cwd=None, timeout=90, raw=False):
    result=subprocess.run(args,cwd=cwd,stdout=subprocess.PIPE,stderr=subprocess.PIPE,timeout=timeout,
                          creationflags=getattr(subprocess,'CREATE_NO_WINDOW',0))
    if result.returncode:
        raise Problem(f'Ошибка {Path(args[0]).name} · {args[1]} · код {result.returncode}')
    return result.stdout if raw else result.stdout.decode('utf-8','replace').strip()

# Fetch a URL with a custom user agent and return the response.
def fetch(url, headers=None, method='GET'):
    return urlopen(Request(url,headers={'User-Agent':'RuunPanel',**(headers or {})},method=method),timeout=25)

# Load and return JSON data from a remote URL.
def remote(url):
    with fetch(url) as r: return json.load(r)

# Calculate and return the SHA-256 hash of a file.
def sha(path):
    with path.open('rb') as f: return hashlib.file_digest(f,'sha256').hexdigest()

# Parse a version tag into a tuple of integers.
def version(tag):
    return tuple(map(int,tag.lstrip('v').split('-')[0].split('.')))

# Find the asset named 'koboldcpp.exe' in a release.
def asset(release):
    return next((a for a in release['assets'] if a['name']=='koboldcpp.exe'),None)

# Fetch and return the latest GitHub releases for koboldcpp.
def releases():
    return remote('https://api.github.com/repos/LostRuins/koboldcpp/releases?per_page=20')

# Get the latest tag from a GitHub repository and validate its format.
def github(repo):
    tag=remote('https://api.github.com/repos/'+repo+'/releases/latest')['tag_name']
    require(re.fullmatch(r'v?\d+\.\d+\.\d+',tag),'Неизвестный формат версии')
    return tag

# Fetch Docker image digest or tags from a registry with authentication.
def registry(repo,admin):
    token=remote('https://ghcr.io/token?service=ghcr.io&scope=repository:'+repo+':pull')['token']
    path='/manifests/latest' if admin else '/tags/list'
    headers={'Authorization':'Bearer '+token,'Accept':'application/vnd.oci.image.index.v1+json'}
    with fetch('https://registry.librechat.ai/v2/'+repo+path,headers) as response:
        return response.headers['Docker-Content-Digest'] if admin else json.load(response)['tags']

# Display name, container, repository, Compose service, project
modules={
 'kobold':('KoboldCpp',),'comfy':('ComfyUI',),
 'n8n':('n8n','ruun-n8n-n8n-1','n8nio/n8n','n8n','n8n'),
 'omni':('OmniRoute','omniroute','diegosouzapw/omniroute','omniroute','omni'),
 'redis':('Redis','omniroute-redis','library/redis','redis','omni'),
 'api':('LibreChat','LibreChat','librechat-ai/librechat-api','api','chat'),
 'admin':('Панель LibreChat','admin-panel','librechat-ai/librechat-admin-panel','admin-panel','chat'),
 'rag':('RAG API','rag_api','librechat-ai/librechat-rag-api-dev-lite','rag_api','chat'),
 'stt':('Faster Whisper','stt-local','librechat-stt-local','stt-local','chat'),
 'mongo':('MongoDB','chat-mongodb','library/mongo','mongodb','chat'),
 'vector':('pgvector','vectordb','pgvector/pgvector','vectordb','chat'),
 'search':('Meilisearch','chat-meilisearch','getmeili/meilisearch','meilisearch','chat')}
native=('kobold','comfy')
base=Path(__file__).resolve().parent
# Standalone worker defaults follow the EXE, including the nested portable layout.
if base.name.lower()=='app' and (base.parent/'AIControlPanel.exe').is_file():
    base=base.parent
backups=base/'backups'
integrations=base/'integrations'
stt=integrations/'local-stt'
comfyurl='https://github.com/Comfy-Org/ComfyUI.git'

# Initialize global variables with paths and settings from the config.
def init(config):
    global exe,root,python,docker,projects,uv
    exe=Path(config['KoboldExecutable'])
    root=Path(config['ComfyRoot'])
    python=Path(config['ComfyPython'])
    docker=config['DockerExecutable'] or 'docker.exe'
    chat=Path(config['LibreChatDirectory'])
    projects={'chat':[chat/'docker-compose.yml',chat/'docker-compose.override.yml'],
              'n8n':[integrations/'n8n/compose.yaml'],'omni':[Path(config['OmniRouteDirectory'])/'compose.yaml']}
    uv=Path(shutil.which('uv') or root.parent/'standalone-env/uv.exe')

# Run Docker Compose with specified files and arguments.
def compose(key,*args,extra=None):
    files=projects[modules[key][4]]
    opts=[a for f in files+([extra] if extra else []) for a in ('-f',str(f))]
    return run(docker,'compose',*opts,*args,cwd=files[0].parent,timeout=1800)

# Inspect a Docker container and validate its configuration.
def inspect(key):
    name=modules[key][1]
    result=run(docker,'ps','-aq','--filter','name=^/'+name+'$',timeout=15)
    if not result: return None
    data=json.loads(run(docker,'inspect','--type','container',name))[0]
    labels=data['Config']['Labels']
    require(labels.get('com.docker.compose.service')==modules[key][3],'Другой сервис с тем же именем')
    files=[Path(x) for x in labels.get('com.docker.compose.project.config_files','').split(',')]
    require(files==projects[modules[key][4]],'Другой проект Compose')
    return data

# Extract and return the version of faster-whisper from a container.
def whisper(data):
    buf=run(docker,'cp',data['Id']+':/srv/requirements.txt','-',raw=True)
    with tarfile.open(fileobj=io.BytesIO(buf)) as tar:
        return re.search(rb'faster-whisper==([\d.]+)',tar.extractfile(tar.next()).read()).group(1).decode()

# Return the local version of a module or its hash if it exists.
def local(key):
    if key=='kobold':
        if not exe.is_file(): return None
        return 'sha256:'+sha(exe)
    if key=='comfy':
        if not (root/'main.py').is_file(): return None
        require(python.is_file(),'Отсутствует Python ComfyUI')
        return re.search(r'__version__\s*=\s*["\x27]([\d.]+)',(root/'comfyui_version.py').read_text()).group(1)
    data=inspect(key)
    if not data: return None
    if key=='admin':
        require(data['Config']['Image'].startswith('registry.librechat.ai/'+modules[key][2]),'Другой источник образа')
        refs=json.loads(run(docker,'image','inspect',data['Image'],'--format','{{json .RepoDigests}}'))
        return next(r.split('@')[1] for r in refs if modules[key][2]+'@' in r)
    if key=='stt':
        require(data['Config']['Image'].split(':')[0]==modules[key][2],'Другой источник STT')
        return whisper(data)
    image=data['Config']['Image'].removeprefix('docker.io/').removeprefix('registry.librechat.ai/')
    repo,_,tag=image.rpartition(':')
    require(repo.removeprefix('library/')==modules[key][2].removeprefix('library/'),'Другой источник образа')
    return tag

# Determine the latest version of a module from various sources.
def latest(key,old):
    if key=='comfy': return github('Comfy-Org/ComfyUI').lstrip('v')
    if key=='stt': return remote('https://pypi.org/pypi/faster-whisper/json')['info']['version']
    repo=modules[key][2]
    if key=='n8n':
        tag=remote('https://registry.npmjs.org/n8n/latest')['version']
        require(re.fullmatch(r'\d+\.\d+\.\d+',tag),'Некорректный тег')
        remote('https://hub.docker.com/v2/repositories/n8nio/n8n/tags/'+tag)
        return tag
    if key=='admin': return registry(repo,True)
    if key in ('api','rag'): tags=registry(repo,False)
    else:
        query='?page_size=100'
        if key in ('mongo','redis'): query+='&name=' + '.'.join(old.split('.')[:2])+'.'
        tags=[x['name'] for x in remote('https://hub.docker.com/v2/repositories/'+repo+'/tags'+query)['results']]
    suffix=old[old.find('-'):] if '-' in old else ''
    pattern=('v' if old.startswith('v') else '')+r'\d+\.\d+\.\d+'+re.escape(suffix)
    options=[tag for tag in tags if re.fullmatch(pattern,tag)]
    if key in ('mongo','redis','search','vector'):
        n=2 if key in ('mongo','redis') else 1
        options=[tag for tag in options if version(tag)[:n]==version(old)[:n]]
    require(options,'Нет подходящих тегов в реестре')
    return max(options,key=version)

# Find the most recent backup file for a module.
def last(key):
    for path in sorted(backups.glob(key+'-*/state.json'),reverse=True):
        if not (path.parent/'restored').exists(): return path

# Determine the version of Meilisearch from its data directory.
def search_version():
    data=inspect('search')
    require(data is not None,'Нет контейнера Meilisearch')
    paths=[Path(m['Source']) for m in data['Mounts'] if m['Destination']=='/meili_data' and m['Type']=='bind']
    require(len(paths)==1,'Проверьте каталог данных Meilisearch')
    path=paths[0]/'data.ms'/'VERSION'
    require(path.is_file(),'Версия базы Meilisearch не определена')
    value=path.read_text(encoding='ascii').strip()
    require(re.fullmatch(r'\d+\.\d+\.\d+',value),'Неизвестная версия базы Meilisearch')
    return 'v'+value

# Scan a module to determine its status and version information.
def scan(key):
    copy=last(key) if key!='search' else None
    row=dict(Id=key,Name=modules[key][0],Installed='Не проверено',Local='—',Target='—',Ready=False,Rollback=bool(copy),Backup=copy.parent.name if copy else None)
    try:
        old=local(key)
        if old is None:
            row.update(Installed='Не найден',Status='Проверьте путь' if key in native else 'Нет контейнера')
            return row
        row.update(Installed='Да',Local=old)
        if key=='search':
            db=search_version()
            row.update(Target=db,Status=('Версия закреплена по базе · обновление через миграцию' if db==old
                                       else 'Несовместимость · база '+db+' · проверьте образ'))
            return row
        if key=='kobold':
            items=[r for r in releases() if not r['draft'] and not r['prerelease'] and asset(r)]
            new=items[0]['tag_name'].lstrip('v')
            row['Target']=new
            old=next((r['tag_name'].lstrip('v') for r in items if asset(r).get('digest')==old),None)
            require(old,'Хеш EXE не распознан')
            row['Local']=old
        else: new=latest(key,old)
        row['Target']=new
        if key=='admin':
            require(re.fullmatch('sha256:[0-9a-f]{64}',new),'Нет хеша реестра')
            newer=new!=old
        else:
            require(all(re.fullmatch(r'v?\d+\.\d+\.\d+(-[a-z0-9-]+)?',x) for x in (old,new)),'Неизвестная версия')
            newer=version(new)>version(old)
        row.update(Ready=newer,Status='Доступно обновление' if newer else ('Актуально' if old==new else 'Локальная новее'))
    except Problem as e: row['Status']=str(e)
    except HTTPError as e: row['Status']='Реестр · HTTP '+str(e.code)
    except (OSError,subprocess.TimeoutExpired): row['Status']='Проверьте доступ и сеть'
    except Exception: row['Status']='Версия не подтверждена'
    return row
# Write content to a file after creating a temporary backup.
def replace(path,content):
    tmp=path.with_name(path.name+'.ruun-'+os.urandom(6).hex())
    with tmp.open('xb') as f: f.write(content)
    os.replace(tmp,path)

# Check if a process is running and raise an error if it is.
def stopped(path):
    # Check by process name without obtaining command lines.
    rows=run('tasklist.exe','/FI','IMAGENAME eq '+path.name,'/FO','CSV','/NH')
    require('"'+path.name.lower()+'"' not in rows.lower(),'Сначала остановите KoboldCpp.')

# Download a release file and verify its SHA-256 hash.
def download(dest,target):
    r=next(r for r in releases() if r['tag_name'].lstrip('v')==target and not r['prerelease'] and not r['draft'])
    info=asset(r)
    require(info['browser_download_url'].startswith('https://github.com/LostRuins/koboldcpp/releases/download/'),'Неверный источник')
    with fetch(info['browser_download_url']) as response,dest.open('xb') as out:
        total=0
        while chunk:=response.read(4*1024*1024):
            out.write(chunk)
            total+=len(chunk)
            step('Загрузка EXE · '+str(100*total//info['size'])+'%')
    require('sha256:'+sha(dest)==info['digest'],'SHA-256 не совпадает. Замена отменена.')

# Wait for a container to start and pass health checks.
def watch(key,seconds=75):
    for _ in range(seconds//3):
        data=inspect(key)
        require(data and data['State']['Running'],'Контейнер не запустился')
        health=data['State'].get('Health',{}).get('Status')
        require(health!='unhealthy','Проверка контейнера не пройдена')
        url={'n8n':'http://127.0.0.1:5678/healthz/readiness','api':'http://127.0.0.1:3080/api/config',
             'admin':'http://127.0.0.1:3000/','omni':'http://127.0.0.1:20128/'}.get(key)
        if health!='starting':
            if not url:
                time.sleep(3)
                require(inspect(key)['State']['Running'],'Процесс завершился')
                return
            try:
                with urlopen(url,timeout=2) as r:
                    if r.status==200: return
            except OSError: pass
        time.sleep(3)
    raise Problem('Сервис не подтвердил готовность')

# Start a Docker container and wait for it to become healthy.
def start_container(key,running,extra=None):
    compose(key,'up','-d' if running else '--no-start','--no-deps','--no-build','--pull','never','--force-recreate',modules[key][3],extra=extra)
    if running: watch(key)

# Replace the image field in the specified service block of the Docker Compose file.
def patch_image(key,path,image):
    # Only replace an explicit image in the selected service block.
    text=path.read_bytes().decode('utf8')
    service=modules[key][3]
    block=re.search(r'(?ms)^  '+re.escape(service)+r':[ \t]*\r?\n.*?(?=^  [^ \r\n#]|^\w|\Z)',text)
    require(block,'Не найден раздел Compose')
    part=block.group()
    pattern=r'(?m)^    image: +[^\s#]+'
    if key=='stt' and not re.search(pattern,part):
        part=part.replace('\n','\n    image: '+image+'\n',1)
    else:
        require(len(re.findall(pattern,part))==1,'Нестандартное поле image')
        part=re.sub(pattern,'    image: '+image,part)
    return (text[:block.start()]+part+text[block.end():]).encode()

# Save the current application state to a JSON file in the specified folder.
def save_state(folder,state):
    replace(folder/'state.json',json.dumps(state).encode())

# Archive each writable mount separately and check that its tar stream can be read.
def backup_data(data,folder):
    for m in data['Mounts']:
        if not m['RW']: continue
        name=m['Destination']
        archive=folder/(name.strip('/').replace('/','_')+'.tar')
        step('Копирование данных · '+name)
        with archive.open('xb') as f:
            cp=subprocess.run([docker,'cp',data['Id']+':'+name,'-'],stdout=f,stderr=subprocess.PIPE,timeout=3600,creationflags=subprocess.CREATE_NO_WINDOW)
        require(not cp.returncode and archive.stat().st_size>=1024,'Не удалось сохранить данные контейнера')
        with tarfile.open(archive) as tar:
            for _ in tar: pass

# Verify and update the Docker container for the specified module using the new version.
def docker_update(key,folder,state):
    _,name,repo,service,project=modules[key]
    data=inspect(key)
    require(data and data['State']['Status'] in ('running','exited','created'),'Контейнер меняет состояние')
    files=projects[project]
    path=files[-1] if key in ('api','rag','stt') else files[0]
    require(compose(key,'ps','-aq',service) in (data['Id'],data['Id'][:12]),'Контейнер не соответствует проекту')
    require(not any(m['Type']=='volume' and re.fullmatch('[0-9a-f]{64}',m['Name']) for m in data['Mounts']),'Обнаружен анонимный том. Требуется ручная миграция.')
    tag=state['new']
    image=repo+':'+tag
    paths=[]
    if key=='admin':
        image='registry.librechat.ai/'+repo+'@'+tag
    elif key in ('api','rag'): image='registry.librechat.ai/'+image
    elif key=='stt':
        req=stt/'requirements.txt'
        content=req.read_bytes()
        original=('faster-whisper=='+state['old']).encode()
        require(content.count(original)==1,'Проверьте версию requirements.txt')
        paths.append((req,content.replace(original,('faster-whisper=='+tag).encode())))
        image='librechat-stt-local:ruun-'+tag
    paths.append((path,patch_image(key,path,image)))
    require(shutil.disk_usage(folder).free > int(data.get('SizeRootFs') or 0)+1024**3,'На диске резервных копий меньше 1 ГиБ')
    state.update(files=[],running=data['State']['Running'],oldimage=data['Image'],service=service)
    for i,(p,content) in enumerate(paths):
        shutil.copy2(p,folder/f'file{i}')
        state['files'].append([str(p),sha(p),hashlib.sha256(content).hexdigest()])
    step('Сохранение прежнего образа и конфигурации')
    run(docker,'image','save','-o',folder/'image.tar',data['Image'],timeout=3600)
    state['archive']=sha(folder/'image.tar')
    if key=='stt':
        build=folder/'build'
        build.mkdir()
        for filename in ['Dockerfile','app.py']: shutil.copy2(stt/filename,build/filename)
        (build/'requirements.txt').write_bytes(paths[0][1])
        step('Сборка образа Faster Whisper')
        run(docker,'build','-t',image,build,timeout=3600)
    else:
        step('Загрузка выбранного образа')
        run(docker,'pull',image,timeout=3600)
    state['newimage']=run(docker,'image','inspect',image,'--format','{{.Id}}')
    require(inspect(key)['Id']==data['Id'],'Контейнер изменился. Повторите проверку.')
    if state['running']: compose(key,'stop',service)
    try:
        backup_data(data,folder)
        require(all(sha(Path(p))==before for p,before,_ in state['files']),'Настройки изменились')
        save_state(folder,state)
    except Exception:
        if state['running']: compose(key,'start',service)
        raise
    for p,content in paths: replace(p,content)
    compose(key,'config','-q')
    step('Пересоздание только выбранного сервиса и проверка')
    start_container(key,state['running'])
    require(inspect(key)['Image']==state['newimage'] and local(key)==tag,'Установленная версия не подтверждена')

# Execute a git command in the project root directory with the specified arguments.
def git(*args):
    return run('git','-C',root,*args,timeout=900)

# Ensure ComfyUI has no local changes and is not running before proceeding.
def comfy_stopped():
    require(not git('status','--porcelain','--untracked-files=no'),'В ComfyUI есть локальные правки')
    require(python.resolve()==(root/'.venv/Scripts/python.exe').resolve(),'Для обновления нужна штатная .venv')
    import socket
    with socket.socket() as sock:
        require(sock.connect_ex(('127.0.0.1',8188))!=0,'Сначала остановите ComfyUI.')

# Back up the current environment before switching the existing ComfyUI checkout to a release.
def comfy_update(folder,state):
    comfy_stopped()
    require(uv.is_file(),'Не найден uv для установки зависимостей')
    old=git('rev-parse','HEAD')
    branch=git('branch','--show-current')
    step('Получение официального релиза ComfyUI')
    git('fetch','--no-tags',comfyurl,'refs/tags/v'+state['new'])
    commit=git('rev-parse','FETCH_HEAD^{commit}')
    step('Копирование окружения ComfyUI')
    shutil.copytree(root/'.venv',folder/'env',symlinks=True)
    require(git('rev-parse','HEAD')==old and not git('status','--porcelain','--untracked-files=no'),'Файлы изменились во время копирования')
    state.update(commit=commit,previous=old,branch=branch,path=str(root))
    save_state(folder,state)
    git('checkout','--detach',commit)
    step('Установка зависимостей в .venv')
    run(uv,'pip','install','--python',python,'-r',root/'requirements.txt',cwd=root,timeout=3600)
    run(uv,'pip','check','--python',python,cwd=root)
    run(python,'main.py','--help',cwd=root)
    require(local('comfy')==state['new'],'Версия ComfyUI не совпадает')

# Revert the specified module to its previously saved state from the backup.
def rollback(key,folder):
    state=json.loads((folder/'state.json').read_text())
    require(state['key']==key,'Резервная копия не подходит')
    step('Возврат предыдущей версии')
    if key=='kobold':
        stopped(exe)
        require(str(exe)==state['path'] and sha(exe) in (state['before'],state['after']),'EXE изменился')
        require(sha(folder/'old.exe')==state['before'],'Повреждена копия')
        # Stage the executable beside its destination before replacing the installed copy.
        temp=exe.with_suffix('.restore-'+os.urandom(6).hex())
        shutil.copy2(folder/'old.exe',temp)
        os.replace(temp,exe)
    elif key=='comfy':
        comfy_stopped()
        require(state['path']==str(root) and git('rev-parse','HEAD') in (state['previous'],state['commit']),'Ревизия изменилась')
        require(not git('status','--porcelain','--untracked-files=no'),'Есть изменения в файлах ComfyUI')
        require((folder/'env'/'Scripts'/'python.exe').is_file(),'Нет копии окружения ComfyUI')
        branch=state['branch']
        # Prepare a complete environment before switching the checkout and swapping directories.
        restored=root/('.ruun-restore-'+os.urandom(6).hex())
        shutil.copytree(folder/'env',restored,symlinks=True)
        if branch and git('rev-parse','refs/heads/'+branch)==state['previous']: git('checkout',branch)
        else: git('checkout','--detach',state['previous'])
        prior=root/('.ruun-previous-'+os.urandom(6).hex())
        (root/'.venv').rename(prior)
        try: restored.rename(root/'.venv')
        except Exception:
            prior.rename(root/'.venv')
            raise
    else:
        allowed=projects[modules[key][4]]+([stt/'requirements.txt'] if key=='stt' else [])
        for i,(p,before,after) in enumerate(state['files']):
            require(Path(p) in allowed and sha(Path(p)) in (before,after) and sha(folder/f'file{i}')==before,'Файл изменился после обновления. Автооткат остановлен.')
        current=inspect(key)
        require(not current or current['Image'] in (state['oldimage'],state['newimage']),'Образ изменился')
        require(sha(folder/'image.tar')==state['archive'],'Повреждён архив образа')
        run(docker,'image','load','-i',folder/'image.tar',timeout=3600)
        for i,(p,_,_) in enumerate(state['files']): replace(Path(p),(folder/f'file{i}').read_bytes())
        # Preserve the original image name for version discovery.
        ref=state['ref']
        if '@' not in ref:
            run(docker,'tag',state['oldimage'],ref)
        start_container(key,state['running'])
        require(inspect(key)['Image']==state['oldimage'],'Образ не восстановлен')
    # Mark this backup as consumed only after the selected restore has completed.
    (folder/'restored').touch()

# Install the specified module into a new directory with the correct version.
def install(key,dest):
    require(key in native and dest.is_absolute() and not dest.exists(),'Выберите новую папку')
    dest.mkdir(parents=True)
    if key=='kobold':
        tag=github('LostRuins/koboldcpp').lstrip('v')
        download(dest/'verified.part',tag)
        (dest/'verified.part').rename(dest/'koboldcpp.exe')
    else:
        tag=github('Comfy-Org/ComfyUI')
        step('Клонирование ComfyUI')
        run('git','clone','--branch',tag,'--depth','1',comfyurl,dest,timeout=1800)
        run('py','-3.13','-m','venv',dest/'.venv',timeout=300)
        interpreter=dest/'.venv/Scripts/python.exe'
        step('Установка PyTorch CUDA 13.0 и зависимостей')
        run(interpreter,'-m','pip','install','torch','torchvision','torchaudio','--index-url','https://download.pytorch.org/whl/cu130',timeout=3600)
        run(interpreter,'-m','pip','install','-r',dest/'requirements.txt',timeout=3600)
        run(interpreter,'main.py','--help',cwd=dest)
    step('Установлено в '+str(dest)+'. Выберите новые пути в настройках Ruun.')

# Route the maintenance request through the checks required by its target and action.
def main(req):
    init(req['Config'])
    action=req['Action']
    if action=='scan':
        with concurrent.futures.ThreadPoolExecutor(5) as pool:
            jobs=[pool.submit(scan,k) for k in modules]
            for job in concurrent.futures.as_completed(jobs): emit(Row=job.result())
        return
    key=req['Id']
    require(key in modules,'Неизвестный модуль')
    # Check the database version before changing the search service in either direction.
    if key=='search' and action in ('update','rollback'):
        raise Problem('Смена версии Meilisearch требует отдельной проверки базы и резервной копии.')
    if action=='create':
        require(key not in native and inspect(key) is None,'Контейнер уже существует')
        require(all(p.is_file() for p in projects[modules[key][4]]),'Отсутствует проект Compose')
        step('Создание остановленного контейнера из локального проекта')
        compose(key,'up','--no-start','--no-deps',modules[key][3])
        require(inspect(key) is not None,'Контейнер не найден после создания')
        step('Контейнер создан без запуска.')
        return
    if action=='install':
        return install(key,Path(req['Folder']))
    if action=='rollback':
        path=last(key)
        require(path,'Нет резервной копии')
        require(not req.get('Backup') or req['Backup']==path.parent.name,'Список копий изменился. Откройте историю заново.')
        require(not path.parent.is_symlink() and not path.parent.is_junction() and not path.is_symlink(),'Ссылка вместо копии')
        return rollback(key,path.parent)
    require(action=='update','Неизвестное действие')
    step('Повторная проверка версии')
    row=scan(key)
    require(row['Ready'] and row['Local']==req['Local'] and row['Target']==req['Target'],'Версии изменились или источник недоступен. Повторите проверку.')
    state=dict(key=key,old=row['Local'],new=row['Target'])
    folder=backups/(key+'-'+datetime.datetime.now().strftime('%Y%m%d-%H%M%S-%f'))
    folder.mkdir(parents=True)
    step('Резервная копия · '+str(folder))
    try:
        if key=='kobold':
            stopped(exe)
            shutil.copy2(exe,folder/'old.exe')
            for f in exe.parent.glob('*.kcpps'): shutil.copy2(f,folder/f.name)
            temp=exe.with_suffix('.part-'+os.urandom(6).hex())
            download(temp,state['new'])
            stopped(exe)
            state.update(path=str(exe),before=sha(folder/'old.exe'),after=sha(temp))
            require(sha(exe)==state['before'],'EXE изменился')
            save_state(folder,state)
            os.replace(temp,exe)
            require(sha(exe)==state['after'],'Ошибка проверки EXE')
        elif key=='comfy': comfy_update(folder,state)
        else:
            state['ref']=inspect(key)['Config']['Image']
            docker_update(key,folder,state)
    except Exception:
        if (folder/'state.json').exists():
            step('Ошибка проверки. Копия сохранена. Доступен откат версии.')
        raise
    step('Проверка завершена · '+state['new'])

if __name__=='__main__':
    try:
        request=json.load(sys.stdin)
        backups=Path(request.get('BackupRoot',backups))
        integrations=Path(request.get('Integrations',integrations))
        stt=integrations/'local-stt'
        if request['Action']!='scan':
            import msvcrt
            backups.mkdir(parents=True,exist_ok=True)
            lock=(backups/'maintenance.lock').open('a+b')
            try: msvcrt.locking(lock.fileno(),msvcrt.LK_NBLCK,1)
            except OSError: raise Problem('Другая операция обновления ещё выполняется')
        main(request)
        emit(Done=True)
    except Problem as ex: emit(Error=str(ex))
    except HTTPError as ex: emit(Error='Реестр недоступен · HTTP '+str(ex.code))
    except subprocess.TimeoutExpired: emit(Error='Истекло время операции. Проверьте состояние модуля.')
    except Exception as ex: emit(Error='Операция прервана · '+type(ex).__name__+'. Проверьте пути, место на диске и доступность сервисов.')
