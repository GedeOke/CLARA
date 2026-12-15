"""Convert one pinned YOLOv5n checkpoint into decoded ONNX without importing training code."""
import collections
import hashlib
import io
import json
from pathlib import Path
import pickle
import sys
import zipfile

import numpy as np
import onnx
from onnx import helper as h, numpy_helper as nh

source = Path(sys.argv[1])
if hashlib.sha256(source.read_bytes()).hexdigest() != "be253774a66472ad4a20e6201ce6d71c9cd06cbae3861ff8e6a50dc0993d08e3":
    raise ValueError("Expected the pinned keremberke YOLOv5n checkpoint")
archive = zipfile.ZipFile(source)
root = archive.namelist()[0].split("/")[0]


class Layer:
    def __getattr__(self, name):
        for key in ("_modules", "_parameters", "_buffers"):
            if name in self.__dict__.get(key, {}):
                return self.__dict__[key][name]
        raise AttributeError(name)


def tensor(storage, offset, shape, stride, *_):
    return np.ndarray(shape, storage.dtype, storage, offset * storage.itemsize,
                      tuple(s * storage.itemsize for s in stride)).astype(np.float32)


class Weights(pickle.Unpickler):
    def find_class(self, module, name):
        if module.startswith(("torch.nn.modules.", "yolov5.models.")):
            return type(name, (Layer,), {})
        return {("collections", "OrderedDict"): collections.OrderedDict,
                ("__builtin__", "set"): set,
                ("torch", "HalfStorage"): np.float16,
                ("torch", "FloatStorage"): np.float32,
                ("torch", "LongStorage"): np.int64,
                ("torch._utils", "_rebuild_parameter"): lambda value, *_: value,
                ("torch._utils", "_rebuild_tensor_v2"): tensor}[module, name]

    def persistent_load(self, item):
        _, dtype, key, _, count = item
        return np.frombuffer(archive.read(f"{root}/data/{key}"), dtype, count)


model = Weights(io.BytesIO(archive.read(f"{root}/data.pkl"))).load()["model"]
layers = list(model.model._modules.values())
names = [model.names[i] for i in range(len(model.names))]
nodes, weights = [], []


def op(kind, *values, **attrs):
    inputs = []
    for value in values:
        if isinstance(value, str):
            inputs.append(value)
        else:
            key = f"w{len(weights)}"
            weights.append(nh.from_array(np.asarray(value), key))
            inputs.append(key)
    out = f"n{len(nodes)}"
    nodes.append(h.make_node(kind, inputs, [out], **attrs))
    return out


def apply(m, x):
    kind = type(m).__name__
    if kind == "Conv":
        c, b = m.conv, m.bn
        scale = b.weight / np.sqrt(b.running_var + b.eps)
        y = op("Conv", x, c.weight * scale[:, None, None, None], b.bias - b.running_mean * scale,
               strides=list(c.stride), pads=list(c.padding) * 2, group=c.groups)
        return op("Mul", y, op("Sigmoid", y))
    if kind == "Bottleneck":
        y = apply(m.cv2, apply(m.cv1, x))
        return op("Add", x, y) if m.add else y
    if kind == "C3":
        y = apply(m.cv1, x)
        for child in m.m._modules.values():
            y = apply(child, y)
        return apply(m.cv3, op("Concat", y, apply(m.cv2, x), axis=1))
    if kind == "SPPF":
        pool = [apply(m.cv1, x)]
        for _ in range(3):
            pool.append(op("MaxPool", pool[-1], kernel_shape=[5, 5], pads=[2]*4, strides=[1, 1]))
        return apply(m.cv2, op("Concat", *pool, axis=1))
    if kind == "Upsample":
        return op("Resize", x, "", np.array([1, 1, 2, 2], np.float32),
                  mode="nearest", coordinate_transformation_mode="asymmetric", nearest_mode="floor")
    if kind == "Concat":
        return op("Concat", *x, axis=1)
    if kind != "Detect":
        raise ValueError(kind)
    heads = []
    for index, conv in enumerate(m.m._modules.values()):
        step = 8 << index
        side = 640 // step
        y = op("Conv", x[index], conv.weight, conv.bias)
        y = op("Reshape", y, np.array([1, 3, m.no, side, side], np.int64))
        y = op("Sigmoid", op("Transpose", y, perm=[0, 1, 3, 4, 2]))
        def part(a, b):
            return op("Slice", y, *[np.array([v], np.int64) for v in (a, b, 4)])
        grid = np.indices((side, side))[::-1].transpose(1, 2, 0).astype(np.float32)
        xy = op("Mul", op("Add", op("Mul", part(0, 2), np.float32(2)), grid - .5), np.float32(step))
        wh = part(2, 4)
        wh = op("Mul", op("Mul", wh, wh), m.anchors[index].reshape(1, 3, 1, 1, 2) * (4 * step))
        heads.append(op("Reshape", op("Concat", xy, wh, part(4, m.no), axis=4),
                        np.array([1, -1, m.no], np.int64)))
    return op("Concat", *heads, axis=1)


outputs = ["images"]
for layer in layers:
    refs = layer.f
    def resolve(i):
        return outputs[-1] if i == -1 else outputs[i+1]
    outputs.append(apply(layer, resolve(refs) if isinstance(refs, int) else [resolve(i) for i in refs]))
graph = h.make_graph(nodes, "village", [h.make_tensor_value_info("images", 1, [1, 3, 640, 640])],
                     [h.make_tensor_value_info(outputs[-1], 1, [1, 25200, len(names)+5])], weights)
result = h.make_model(graph, opset_imports=[h.make_opsetid("", 17)])
h.set_model_props(result, {"clara.labels": json.dumps(names), "clara.format": "yolov5"})
onnx.checker.check_model(result)
onnx.save(result, sys.argv[2])
print(names)
