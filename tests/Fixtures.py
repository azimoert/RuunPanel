"""Build inert local assets for the panel's offline tests using only the Python standard library.
The files exercise metadata readers and workflow editing. They never run a model or a service.
"""
import json
import struct
import zlib


def write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open('xb') as stream:
        stream.write(data)


def encode(value):
    return json.dumps(value, separators=(',', ':')).encode()


# Emit just the metadata and tensor descriptor space used by the GGUF reader.
def gguf(architecture):
    def field(name):
        return struct.pack('<Q', len(name)) + name.encode()
    return (struct.pack('<4sIQQ', b'GGUF', 3, 1, 2)
            + field('general.architecture') + struct.pack('<I', 8) + field(architecture)
            + field(architecture + '.context_length') + struct.pack('<II', 4, 40960)
            + bytes(24))


# Keep a single scalar so header offsets and bounds can be checked without weights.
def weights():
    header = encode({'sample': {'dtype': 'F32', 'shape': [1], 'data_offsets': [0, 4]}})
    header += b' ' * (-len(header) % 8)
    return struct.pack('<Q', len(header)) + header + bytes(4)


def node(kind, **inputs):
    return {'class_type': kind, 'inputs': inputs}


# Use only nodes required by the editor and graph checks. These are not renderable presets.
def graph(family, reference=False):
    video = family == 'wan2.2'
    sampler = node('KSampler', seed=1, steps=20, cfg=2.0, denoise=1.0,
                   sampler_name='uni_pc', scheduler='simple', model=['48' if video else '37', 0])
    result = {
        '37': node('UNETLoader', unet_name=family + '.safetensors'),
        '38': node('CLIPLoader', clip_name='encoder.safetensors'),
        '18:3': node('VAELoader', vae_name='flux2-vae_small.safetensors'),
        '6': node('CLIPTextEncode', text=''),
        '3' if video else '18:7': sampler,
    }
    if reference:
        result['60'] = node('LoadImage', image='')
    if video:
        result['48'] = node('ModelSamplingSD3', shift=8.0, model=['37', 0])
        result['55'] = node('Wan22ImageToVideoLatent', width=608, height=608, length=49, batch_size=1)
        if reference:
            result['55']['inputs']['start_image'] = ['60', 0]
        result['57'] = node('CreateVideo', fps=24)
        result['58'] = node('SaveVideo', filename_prefix='test', **{'format.codec': 'h264'})
    else:
        result['18:6'] = node('EmptyFlux2LatentImage', width=640, height=640, batch_size=1)
        result['9'] = node('SaveImage', filename_prefix='test')
        if reference:
            result['17'] = node('ReferenceMultiLatent', resolution='megapixels',
                                **{'resolution.megapixels': 1.0})
    return result


# A valid single-pixel PNG carries a ComfyUI prompt chunk before the compressed raster.
def png(prompt):
    def chunk(tag, data):
        return struct.pack('>I', len(data)) + tag + data + struct.pack('>I', zlib.crc32(tag + data))
    return (b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', 1, 1, 8, 2, 0, 0, 0))
            + chunk(b'tEXt', b'prompt\0' + prompt)
            + chunk(b'IDAT', zlib.compress(bytes(4))) + chunk(b'IEND', b''))


# Only the MP4 metadata tree is needed for history recovery. No video decoder is involved.
def mp4(prompt):
    def box(tag, data):
        return struct.pack('>I', len(data) + 8) + tag + data
    key = struct.pack('>I', 1)
    keys = box(b'keys', bytes(4) + key + box(b'mdta', b'prompt'))
    entries = box(b'ilst', box(key, box(b'data', bytes(8) + prompt)))
    return box(b'moov', box(b'udta', box(b'meta', bytes(4) + keys + entries)))


def populate(app):
    ai = app / 'AI'
    bridge = app / 'integrations/comfyui-mcp'
    comfy = ai / 'Comfy-Installs/ComfyUI/ComfyUI'
    # Empty executables stand in for existing paths during validation only.
    for path in ['Engine/KoboldCpp/koboldcpp.exe', 'Interfaces/OpenWebUI/Runtime/python/Scripts/open-webui.exe',
                 'AnythingLLM/AnythingLLM.exe', 'Comfy-Installs/ComfyUI/ComfyUI/.venv/Scripts/python.exe']:
        write(ai / path, b'')
    (ai / 'Data/OpenWebUI').mkdir(parents=True)
    for name in ['docker-compose.yml', 'docker-compose.override.yml']:
        write(ai / 'Interfaces/LibreChat' / name, b'services: {}')
    write(ai / 'Models/Embeddings/bge-m3-q8_0.gguf', gguf('bert'))
    write(ai / 'Models/LLM/Qwen3-14B-Q4_K_M.gguf', gguf('qwen3'))
    write(bridge / 'server.cjs', b'// test only')
    for folder, names in {
        'diffusion_models': ['moss', 'klein', 'wan2.2', 'sample-a', 'sample-b', 'sample-c'],
        'text_encoders': ['encoder', 'sample-d'],
        'vae': ['flux2-vae_small', 'flux2-vae'],
    }.items():
        for name in names:
            write(comfy / 'models' / folder / (name + '.safetensors'), weights())

    # Persist the unedited workflows before creating their independent history snapshots.
    moss = graph('moss')
    wan = graph('wan2.2')
    for name, data in [('workflow', moss), ('reference-workflow', graph('klein', True)),
                       ('video-workflow', wan), ('wan-fox-api', graph('wan2.2', True))]:
        write(bridge / (name + '.json'), encode(data))
    write(comfy / 'input/reference.png', png(b'{}'))
    output = comfy / 'output/ruun'
    for name, data, container in [('first.png', moss, png), ('second.png', moss, png),
                                  ('video.mp4', wan, mp4), ('unknown.mp4', {}, mp4)]:
        if data:
            data['6']['inputs']['text'] = 'offline ' + name
        write(output / name, container(encode(data)))
